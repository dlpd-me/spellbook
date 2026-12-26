#!/usr/bin/env python3
"""ビルドとテストを走らせる必要があるかを決める。

    python3 tools/ci/plan_tests.py
    python3 tools/ci/plan_tests.py --self-test

GITHUB_OUTPUT の tests に、次のどれかを書く。

    run    走らせる
    light  文書だけの変更なので省く（PR と main への push だけ）
    reuse  同じ内容のビルドとテストが通っているので省く（main への push と手動実行だけ）

**省いてよいと確かめられたときだけ省く。**タグ、やり直し（re-run）、知らないイベント、
差分や過去の結果を調べられなかったときは、すべて run にする。
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import tempfile
from datetime import datetime, timedelta, timezone
from pathlib import Path

WORKFLOW = "ci.yml"
JOB = "build-and-test"

# ci.yml の記録用ステップの名前。後ろに値が付く。変えるときは ci.yml と合わせる。
DECISION_STEP = "判定 "  # plan ジョブ。GITHUB_OUTPUT の tests と同じ値。
TREE_STEP = "検証するツリー "  # テストのジョブ。取り出したコミットのツリー。

# これより古い結果は使わない。ランナーのイメージや、復元のときの脆弱性の監査の結果が変わり得る。
MAX_AGE = timedelta(days=7)

# 文書とみなすのは、直下の .md と、doc/ の文書・画像だけ。ここに無いものはすべてテストする。
# README.md はテストが中身を読む。ライセンスと通知は、名前から分かるものを場所によらず除く。
LIGHT = re.compile(r"[^/]+\.md|doc/.+\.(md|svg|png|jpe?g|gif|webp|ico|sketch)")
ALWAYS_TEST = re.compile(r"README\.md|.*(licen[sc]e|notice|copying|third.?party).*", re.IGNORECASE)


def git(*args: str) -> str:
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True).stdout.strip()


def is_ancestor(a: str, b: str) -> bool:
    code = subprocess.run(["git", "merge-base", "--is-ancestor", a, b], capture_output=True).returncode
    if code not in (0, 1):
        raise RuntimeError(f"{a} と {b} の関係を調べられない")
    return code == 0


def is_light(path: str) -> bool:
    return bool(LIGHT.fullmatch(path)) and not ALWAYS_TEST.fullmatch(path)


def only_light(before: str, after: str) -> bool:
    # 名前の変更は、元と先の両方を見る（ソースを文書へ動かした変更を見落とさない）。
    out = git("diff", "--name-only", "--no-renames", "-z", before, after)
    paths = [p for p in out.split("\0") if p]
    return bool(paths) and all(map(is_light, paths))


def gh_api(path: str):
    out = subprocess.run(["gh", "api", path], check=True, capture_output=True, text=True).stdout
    return json.loads(out)


def step_value(job: dict, prefix: str) -> str | None:
    """ジョブの記録用ステップの名前から値を読む。過去の実行の出力は API で読めないが、名前は読める。"""
    values = [s["name"][len(prefix):] for s in job.get("steps") or []
              if s["name"].startswith(prefix) and s["conclusion"] == "success"]
    return values[0] if len(values) == 1 and values[0] else None


def find_reusable(head: str, on_main: bool, api, now: datetime) -> str | None:
    """head と同じツリーを試した最新の実行が通っていれば、その URL。

    PR の実行が試すのは、PR の先端ではなく、その時点の main と合わせた結果。後からコミットの
    前後関係を見ても何を試したかは分からないので、テストのジョブが取り出したツリーを記録させて比べる。
    """
    tree = git("rev-parse", f"{head}^{{tree}}")
    shas = [head]
    if on_main:
        # PR をマージしたコミットなら、PR の実行は 2 つ目の親に付いている。
        parents = git("rev-list", "--parents", "-n", "1", head).split()[1:]
        if len(parents) == 2:
            shas.append(parents[1])

    repo = os.environ["GITHUB_REPOSITORY"]
    runs = {}
    for sha in shas:
        found = api(f"repos/{repo}/actions/workflows/{WORKFLOW}/runs?head_sha={sha}&per_page=100")
        if found["total_count"] > len(found["workflow_runs"]):
            raise RuntimeError(f"{sha} の実行が多く、最新を決められない")
        runs.update((r["id"], r) for r in found["workflow_runs"] if r["head_sha"] == sha)
    runs.pop(int(os.environ["GITHUB_RUN_ID"]), None)

    def started(run) -> datetime:
        return datetime.fromisoformat(run["run_started_at"].replace("Z", "+00:00"))

    # 新しい順に見る。同じツリーを試した最新の結果だけで決め、それより古い成功は使わない。
    # 何を試したか、どう終わったかが分からない実行に当たったら、そこで諦める。
    for run in sorted(runs.values(), key=lambda r: (started(r), r["id"]), reverse=True):
        if now - started(run) > MAX_AGE or run["status"] != "completed":
            return None
        listed = api(f"repos/{repo}/actions/runs/{run['id']}/jobs?filter=latest&per_page=100")["jobs"]
        jobs = {j["name"]: j for j in listed}
        job = jobs.get(JOB)
        if job is None:
            return None
        if job["conclusion"] == "skipped":
            # 省くと決めて省いた実行は、成功でも失敗でもない。取り消しなどで動かなかったものとは区別する。
            if step_value(jobs.get("plan", {}), DECISION_STEP) in ("light", "reuse"):
                continue
            return None
        tested = step_value(job, TREE_STEP)
        if tested is None:
            return None
        if tested != tree:
            continue
        # 実行全体の成否は見ない。テストの後の発行だけが失敗することもある。
        return run["html_url"] if job["conclusion"] == "success" else None
    return None


def decide(event: str, ref: str, before: str, attempt: int, api=gh_api, now=None) -> tuple[str, str]:
    now = now or datetime.now(timezone.utc)
    head = git("rev-parse", "HEAD")
    on_main = ref == "refs/heads/main"
    if attempt > 1:
        return "run", "やり直しなので、省かずに走らせる"
    if event == "pull_request":
        # 取り出しているのは、main と PR を合わせたコミット。1 つ目の親が main。
        if len(git("rev-list", "--parents", "-n", "1", head).split()) != 3:
            return "run", "PR を main と合わせたコミットではない"
        if only_light("HEAD^1", "HEAD"):
            return "light", "文書だけの変更"
        return "run", "文書以外の変更がある"
    if event == "push" and on_main:
        # 履歴を書き換えた push では、前の先端が履歴に無い。差分では判断しない。
        if before.strip("0") and is_ancestor(before, head) and only_light(before, head):
            return "light", "文書だけの変更"
    elif not (event == "workflow_dispatch" and ref.startswith("refs/heads/")):
        return "run", "タグなど、常に走らせる契機"
    url = find_reusable(head, on_main, api, now)
    if url:
        return "reuse", f"同じ内容のビルドとテストが通っている: {url}"
    return "run", "同じ内容を試して通った実行が無い"


def main() -> int:
    env = os.environ
    try:
        tests, reason = decide(env["GITHUB_EVENT_NAME"], env["GITHUB_REF"], env.get("BEFORE", ""),
                               int(env["GITHUB_RUN_ATTEMPT"]))
    except Exception as e:  # 調べられないときは省かない。
        detail = (getattr(e, "stderr", None) or str(e)).strip().replace("\n", " ")
        print(f"::warning::省けるかを調べられないので、ビルドとテストを走らせる: {detail}")
        tests, reason = "run", "省けるかを調べられなかった"
    print(f"{tests}: {reason}")
    with open(env["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
        f.write(f"tests={tests}\n")
    with open(env["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
        f.write(f"ビルドとテスト: **{'走らせる' if tests == 'run' else '省く'}**（{reason}）\n")
    return 0


def self_test() -> int:
    paths = {
        "doc/a/b.md": True, "doc/mock/a.svg": True, "NOTES.md": True, "doc/図.png": True,
        "README.md": False, "LICENSE": False, "LICENSE.md": False, "doc/THIRD-PARTY-NOTICES.md": False,
        "dist/README.txt": False, "doc/tool.py": False, "doc/data.json": False, "src/a.cs": False,
        "src/a.md": False, "global.json": False, "Directory.Packages.props": False,
        "src/a/packages.lock.json": False, ".github/workflows/ci.yml": False, ".github/a.yml": False,
        "installer/Spellbook.iss": False, "tools/ci/plan_tests.py": False, "tools/a.txt": False,
    }
    results = [(f"分類 {p}", is_light(p), want) for p, want in paths.items()]

    now = datetime(2030, 1, 10, tzinfo=timezone.utc)
    os.environ["GITHUB_REPOSITORY"] = "o/r"

    os.environ["GITHUB_RUN_ID"] = "999"

    def tested(sha, tree, conclusion="success", days=0.0, status="completed", decision="run", run_id=None):
        """sha に付いた実行 1 件。tree はテストのジョブが記録したツリー（None は記録なし）。"""
        steps = [{"name": TREE_STEP + tree, "conclusion": "success"}] if tree else []
        plan = [{"name": DECISION_STEP + decision, "conclusion": "success"}] if decision else []
        jobs = [{"name": "plan", "conclusion": "success", "steps": plan}]
        if conclusion != "absent":
            jobs.append({"name": JOB, "conclusion": conclusion, "steps": steps})
        return {"sha": sha, "days": days, "status": status, "jobs": jobs, "id": run_id}

    def omitted(sha, days=0.0, decision="reuse"):
        return tested(sha, None, "skipped", days, decision=decision)

    def api_with(*runs, total=None):
        """tested の一覧を返す API の代わり。"""
        runs = {r["id"] or i: r for i, r in enumerate(runs, 1)}

        def api(path):
            if "/jobs" in path:
                return {"jobs": runs[int(path.split("/runs/")[1].split("/")[0])]["jobs"]}
            sha = path.split("head_sha=")[1].split("&")[0]
            found = [{"id": i, "head_sha": sha, "html_url": f"run/{i}", "status": r["status"],
                      "run_started_at": (now - timedelta(days=r["days"])).isoformat()}
                     for i, r in runs.items() if r["sha"] == sha]
            return {"total_count": total or len(found), "workflow_runs": found}
        return api

    cwd = os.getcwd()
    with tempfile.TemporaryDirectory() as tmp:
        os.chdir(tmp)
        try:
            for name in ("AUTHOR", "COMMITTER"):
                os.environ[f"GIT_{name}_NAME"] = "test"
                os.environ[f"GIT_{name}_EMAIL"] = "test@example.com"
            git("init", "-q", "-b", "main")

            def commit(path, text="x"):
                Path(path).parent.mkdir(parents=True, exist_ok=True)
                Path(path).write_text(text)
                git("add", "-A")
                git("commit", "-q", "-m", path)
                return git("rev-parse", "HEAD")

            def merge(base, head):
                git("checkout", "-q", "--detach", base)
                git("merge", "-q", "--no-ff", "-m", "merge", head)
                return git("rev-parse", "HEAD")

            base = commit("src/a.cs")
            git("checkout", "-q", "-b", "code")
            code = commit("src/b.cs")
            git("checkout", "-q", "-b", "docs", base)
            docs = commit("doc/a.md")
            git("checkout", "-q", "-b", "moved", base)
            git("mv", "src/a.cs", "a.md")
            git("commit", "-q", "-m", "moved")
            moved = git("rev-parse", "HEAD")
            m_code, m_docs, m_moved = merge(base, code), merge(base, docs), merge(base, moved)
            stale = merge(m_docs, code)  # main が進んだ後に、遅れた PR をマージした

            def tree_of(sha):
                return git("rev-parse", f"{sha}^{{tree}}")

            t_code, t_stale = tree_of(m_code), tree_of(stale)
            ok_pr = api_with(tested(code, t_code))
            zero = "0" * 40
            main_ref, pr_ref, br_ref = "refs/heads/main", "refs/pull/1/merge", "refs/heads/code"

            def broken(path):
                raise RuntimeError("API")

            # 名前, 取り出したコミット, イベント, ref, before, 試行, API, 期待
            cases = [
                ("PR: ソース", m_code, "pull_request", pr_ref, "", 1, broken, "run"),
                ("PR: 文書だけ", m_docs, "pull_request", pr_ref, "", 1, broken, "light"),
                ("PR: ソースを文書へ改名", m_moved, "pull_request", pr_ref, "", 1, broken, "run"),
                ("PR: 文書だけのやり直し", m_docs, "pull_request", pr_ref, "", 2, broken, "run"),
                ("PR: 合わせたコミットではない", docs, "pull_request", pr_ref, "", 1, broken, "run"),
                ("main: 試したPRのマージ", m_code, "push", main_ref, base, 1, ok_pr, "reuse"),
                ("main: 遅れたPRでも、試したツリーと同じ", stale, "push", main_ref, m_docs, 1,
                 api_with(tested(code, t_stale)), "reuse"),
                ("main: 遅れたPRのマージ", stale, "push", main_ref, m_docs, 1, ok_pr, "run"),
                # PR を試した後に main が戻された。PR の先端はマージ前の main を含むが、試したのは別のツリー。
                ("main: PRを試した後にmainが戻された", m_code, "push", main_ref, base, 1,
                 api_with(tested(code, t_stale)), "run"),
                ("main: 手動実行で省いた後のマージ", m_code, "push", main_ref, base, 1,
                 api_with(omitted(code), tested(code, t_code, days=1)), "reuse"),
                ("main: 直接 push", code, "push", main_ref, base, 1, api_with(), "run"),
                ("main: 文書だけ", m_docs, "push", main_ref, base, 1, broken, "light"),
                ("main: 文書とソースをまとめて push", stale, "push", main_ref, base, 1, api_with(), "run"),
                ("main: 前の先端が無い", m_docs, "push", main_ref, zero, 1, api_with(), "run"),
                ("main: 履歴の書き換え", m_docs, "push", main_ref, code, 1, api_with(), "run"),
                ("main: やり直し", m_code, "push", main_ref, base, 2, ok_pr, "run"),
                ("手動: PRで試した先端", code, "workflow_dispatch", br_ref, "", 1, ok_pr, "reuse"),
                ("手動: PRが別のmainと合わせて試した先端", code, "workflow_dispatch", br_ref, "", 1,
                 api_with(tested(code, t_stale)), "run"),
                ("手動: 別のツリーの失敗は関係しない", code, "workflow_dispatch", br_ref, "", 1,
                 api_with(tested(code, t_stale, "failure"), tested(code, t_code, days=1)), "reuse"),
                ("手動: 試していない", code, "workflow_dispatch", br_ref, "", 1, api_with(), "run"),
                ("手動: 文書だけでも省かない", docs, "workflow_dispatch", br_ref, "", 1, api_with(), "run"),
                ("手動: main", m_code, "workflow_dispatch", main_ref, "", 1, ok_pr, "reuse"),
                ("手動: タグを選んだ", m_code, "workflow_dispatch", "refs/tags/v1.2.3", "", 1, ok_pr, "run"),
                ("タグ", m_code, "push", "refs/tags/v1.2.3", zero, 1, ok_pr, "run"),
                ("知らないイベント", m_docs, "schedule", main_ref, "", 1, ok_pr, "run"),
            ]
            # 古い成功の後に、同じコミットで別の実行があった場合。
            old = tested(code, t_code, days=1)
            after = [
                ("失敗", tested(code, t_code, "failure"), "run"),
                ("時間切れ", tested(code, t_code, "timed_out"), "run"),
                ("キャンセル", tested(code, t_code, "cancelled"), "run"),
                ("ツリーを記録する前の失敗", tested(code, None, "failure"), "run"),
                ("ツリーの記録が無い成功", tested(code, None), "run"),
                ("実行中", tested(code, t_code, None, status="in_progress"), "run"),
                ("待機中", tested(code, None, "absent", status="queued"), "run"),
                ("テストのジョブが無い", tested(code, None, "absent"), "run"),
                ("判定の後に取り消されて動かなかった", omitted(code, decision="run"), "run"),
                ("判定が分からないまま動かなかった", omitted(code, decision=None), "run"),
                ("省くと決めて省いた", omitted(code), "reuse"),
                ("成功", tested(code, t_code), "reuse"),
                ("この実行自身", tested(code, None, "absent", status="in_progress", run_id=999), "reuse"),
            ]
            for name, newer, want in after:
                for order in ([newer, old], [old, newer]):  # 一覧の並びには頼らない。
                    cases.append((f"手動: 古い成功の後に {name}", code, "workflow_dispatch", br_ref, "", 1,
                                  api_with(*order), want))
                cases.append((f"main: PRの古い成功の後に {name}", m_code, "push", main_ref, base, 1,
                              api_with(newer, old), want))
            cases += [
                ("手動: 古い失敗の後に成功", code, "workflow_dispatch", br_ref, "", 1,
                 api_with(tested(code, t_code, "failure", 1), tested(code, t_code)), "reuse"),
                ("手動: 省いた実行だけ", code, "workflow_dispatch", br_ref, "", 1, api_with(omitted(code)), "run"),
                ("手動: 結果が古い", code, "workflow_dispatch", br_ref, "", 1,
                 api_with(tested(code, t_code, days=8)), "run"),
                ("main: マージ後の失敗がPRの成功より新しい", m_code, "push", main_ref, base, 1,
                 api_with(tested(m_code, t_code, "failure"), old), "run"),
            ]
            for name, sha, event, ref, before, attempt, api, want in cases:
                git("checkout", "-q", "--detach", sha)
                results.append((name, decide(event, ref, before, attempt, api, now)[0], want))
        finally:
            os.chdir(cwd)

    failed = [r for r in results if r[1] != r[2]]
    for name, got, want in failed:
        print(f"自己テスト: {name}: {got}（期待 {want}）", file=sys.stderr)
    print(f"自己テスト: {len(results) - len(failed)} / {len(results)} 件")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(self_test() if sys.argv[1:] == ["--self-test"] else main())
