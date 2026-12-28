"""The dependency audit runs the same way in CI and in the guide, and an advisory it skips is tied to the pin it was accepted for,
to a reason that still holds, and to a check that says when a release to move to is out."""
from __future__ import annotations

import http.client
import importlib.util
import io
import urllib.error
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[2]
PINS = REPO / "requirements-dev.txt"
# what each skipped advisory is about, in the word a tool would have to write to reach it: the reason given in CONTRIBUTING.md holds only
# while no tool does
UNUSED = {"GHSA-rr9w-vmjp-9cg9": "ImageMath"}


def load():
    path = REPO / "tools" / "setup" / "audit_exceptions.py"
    spec = importlib.util.spec_from_file_location("audit_exceptions", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


audit = load()


def ci_audit() -> list[str]:
    commands = audit.audit_commands(audit.WORKFLOW.read_text(encoding="utf-8"))
    assert len(commands) == 1, "one audit step in the workflow"
    return commands[0]


def test_the_readers_find_commands_skips_and_table_rows():
    step = "        run: python -m pip_audit --strict --ignore-vuln GHSA-aaaa-bbbb-cccc -r requirements-dev.txt\n"
    assert audit.audit_commands(step) == [["--strict", "--ignore-vuln", "GHSA-aaaa-bbbb-cccc", "-r", "requirements-dev.txt"]]
    assert audit.skipped(audit.audit_commands(step)[0]) == ["GHSA-aaaa-bbbb-cccc"]
    assert audit.skipped(["--strict", "--disable-pip", "--no-deps", "--index-url", "x", "-r", "requirements-dev.txt"]) == []
    table = "| Advisory | Accepted for | Why |\n|---|---|---|\n| GHSA-aaaa-bbbb-cccc | `pkg==1.0` | The tools never call it. |\n"
    assert audit.exceptions(table) == {"GHSA-aaaa-bbbb-cccc": ("pkg==1.0", "The tools never call it.")}


def test_a_skip_is_seen_in_every_spelling_the_audit_takes():
    # argparse also takes --ignore-vuln=ID and any unambiguous beginning of the option
    assert audit.skipped(["--strict", "--ignore-vuln=CVE-2000-0001", "-r", "x"]) == ["CVE-2000-0001"]
    assert audit.skipped(["--ignore-v", "CVE-2000-0002", "--ig=CVE-2000-0003"]) == ["CVE-2000-0002", "CVE-2000-0003"]
    assert audit.skipped(["-r", "x", "--ignore-vuln"]) == [""]


def test_a_commented_out_audit_is_no_audit():
    assert audit.audit_commands("      # run: python -m pip_audit --strict -r requirements-dev.txt\n") == []


def test_ci_and_the_guide_run_the_same_audit():
    ci = ci_audit()
    assert "--strict" in ci and ci[-2:] == ["-r", "requirements-dev.txt"], "the audit is strict and reads the reviewed pins"
    # the guide gives the command twice: for PowerShell and for Bash
    assert audit.audit_commands(audit.GUIDE.read_text(encoding="utf-8")) == [ci, ci], "CONTRIBUTING.md gives the audit command CI runs"


def test_every_skipped_advisory_is_listed_with_a_pin_that_is_still_current():
    listed = audit.exceptions(audit.GUIDE.read_text(encoding="utf-8"))
    assert sorted(audit.skipped(ci_audit())) == sorted(listed), "CONTRIBUTING.md's table lists exactly the advisories the audit skips"
    pins = {line.partition(";")[0].strip() for line in PINS.read_text(encoding="utf-8").splitlines()}
    for advisory, (pin, why) in listed.items():
        assert pin in pins, f"{advisory} was accepted for {pin}, which is no longer pinned: drop the exception, or review it for the new pin"
        assert len(why.split()) >= 4, f"{advisory}: say why it is skipped"


def test_the_reason_for_each_skip_still_holds():
    assert sorted(audit.skipped(ci_audit())) == sorted(UNUSED), "UNUSED above names what each skipped advisory is about"
    sources = [path for top in ("tools", "src") for path in (REPO / top).rglob("*.py") if path.resolve() != Path(__file__).resolve()]
    assert len(sources) > 100, "the tools and the spike scripts were found"
    for advisory, word in UNUSED.items():
        users = [path.relative_to(REPO).as_posix() for path in sources if word in path.read_text(encoding="utf-8", errors="replace")]
        assert users == [], f"{advisory} is skipped because nothing here uses {word}, but these do: {users}"


def test_the_dev_pins_repeat_every_runtime_pin():
    # the audit and the exception table go by requirements-dev.txt, and the environment check takes its versions from it
    dev = {line.strip() for line in PINS.read_text(encoding="utf-8").splitlines()}
    runtime = [line.strip() for line in (REPO / "requirements.txt").read_text(encoding="utf-8").splitlines() if "==" in line]
    assert len(runtime) >= 5
    assert [pin for pin in runtime if pin not in dev] == [], "requirements-dev.txt has every line of requirements.txt"


CHECK = "run: python tools/setup/audit_exceptions.py"


def step_with(text: str, run: str) -> list[str]:
    """The stripped lines of the one workflow step that has this run line."""
    blocks: list[list[str]] = [[]]
    for line in text.splitlines():
        if line.lstrip().startswith("- "):
            blocks.append([])
        blocks[-1].append(line.strip())
    found = [block for block in blocks if run in block]
    assert len(found) == 1, f"one step with: {run}"
    return found[0]


SWITCHES = ("if:", "continue-on-error:")


def switches(step: list[str]) -> list[str]:
    """A step's conditions, also when one is written as the step's first key."""
    keys = (line.removeprefix("- ") for line in step)
    return [line for line in keys if line.startswith(SWITCHES)]


def job_switches(text: str) -> list[str]:
    """The conditions written on a job (its keys are indented by four spaces)."""
    return [line.strip() for line in text.splitlines() if line.startswith("    ") and line[4:].startswith(SWITCHES)]


def test_a_switch_is_seen_wherever_it_is_written():
    first_key = "      - if: false\n        name: Audit\n        run: x\n"
    assert switches(step_with(first_key, "run: x")) == ["if: false"]
    muted = "      - continue-on-error: true\n        run: x\n      - name: Other\n        if: always()\n        run: y\n"
    assert switches(step_with(muted, "run: x")) == ["continue-on-error: true"]
    assert switches(step_with(muted, "run: y")) == ["if: always()"]
    job = "jobs:\n  python:\n    continue-on-error: true\n    if: false\n    steps:\n      - if: true\n        run: x\n"
    assert job_switches(job) == ["continue-on-error: true", "if: false"]


def test_neither_the_audit_nor_the_exception_check_can_be_switched_off_quietly():
    text = audit.WORKFLOW.read_text(encoding="utf-8")
    assert switches(step_with(text, "run: python -m pip_audit " + " ".join(ci_audit()))) == []
    # the exception check also runs after a failed step: it never needs the packages, and its answer does not depend on the tests
    assert switches(step_with(text, CHECK)) == ["if: ${{ !cancelled() }}"]
    assert job_switches(text) == [], "no condition on the job"


def test_the_exception_check_is_the_last_step_so_it_never_hides_the_test_results():
    lines = [line.strip() for line in audit.WORKFLOW.read_text(encoding="utf-8").splitlines()]
    tests = [number for number, line in enumerate(lines) if line.startswith("run: python -m pytest ")]
    assert len(tests) == 2 and lines.index(CHECK) > max(tests)
    assert [line for line in lines[lines.index(CHECK) + 1:] if line] == []


ENTRY = {"id": "GHSA-aaaa-bbbb-cccc", "aliases": ["CVE-2000-0001"], "fixed_in": [], "withdrawn": None}


def index(changes: dict):
    """A stand-in for the package index: pkg 1.0 is the newest release and has one advisory with no fixed release."""
    pages = {"pkg/1.0": {"vulnerabilities": [dict(ENTRY)]}, "pkg": {"info": {"version": "1.0"}, "releases": {"1.0": [{}]}}, **changes}
    return pages.__getitem__


def test_an_exception_stays_while_there_is_no_release_to_move_to():
    assert audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index({})) is None
    assert audit.overdue("CVE-2000-0001", "pkg==1.0", index({})) is None, "found by its alias"
    # a fix announced for a version that is not out yet
    announced = {"pkg/1.0": {"vulnerabilities": [dict(ENTRY, fixed_in=["1.1"])]}}
    assert audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index(announced)) is None
    # a newer release that the index still lists for the advisory
    still = {"pkg": {"info": {"version": "1.1"}, "releases": {"1.0": [{}], "1.1": [{}]}}, "pkg/1.1": {"vulnerabilities": [dict(ENTRY)]}}
    assert audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index(still)) is None


def test_a_release_to_move_to_is_a_final_one_above_the_pin_that_was_not_yanked():
    assert audit.newer("13.1.0", "13.0.0") and audit.newer("13.0.1", "13.0") and audit.newer("14", "13.9.9")
    assert not audit.newer("13.0", "13") and not audit.newer("12.9", "13.0.0") and not audit.newer("13.0.0", "13.0.0")
    assert not audit.newer("13.1.0rc1", "13.0.0") and not audit.newer("13.1.0.dev1", "13.0.0")
    # a post release is a final release
    assert audit.newer("13.0.0.post1", "13.0.0") and audit.newer("13.1.0.post1", "13.0.0") and audit.newer("13.0.1", "13.0.0.post2")
    assert not audit.newer("13.0.0", "13.0.0.post1") and not audit.newer("13.0.0.post1", "13.0.0.post1")
    listed = {"pkg/2.0": {"vulnerabilities": [dict(ENTRY, fixed_in=["1.9", "2.1rc1", "2.1"])]}}
    files = {"1.9": [{}], "2.0": [{}], "2.1rc1": [{}], "2.1": [{"yanked": True}]}
    # the fix is out for an older line, as a release candidate, and as a yanked release: nothing to move to yet
    pages = {**listed, "pkg": {"info": {"version": "2.0"}, "releases": files}}
    assert audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==2.0", index(pages)) is None
    pages = {**listed, "pkg": {"info": {"version": "2.1"}, "releases": {**files, "2.1": [{"yanked": True}, {"yanked": False}]}},
             "pkg/2.1": {"vulnerabilities": []}}
    assert "fixed in pkg 2.1:" in audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==2.0", index(pages))


def test_an_older_newest_release_is_nothing_to_move_to():
    # the pinned release was yanked: the index names an older one as its newest, and that one is not listed
    older = {"pkg": {"info": {"version": "0.9"}, "releases": {"0.9": [{}], "1.0": [{"yanked": True}]}}, "pkg/0.9": {"vulnerabilities": []}}
    assert audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index(older)) is None


def test_an_exception_is_overdue_once_a_fixed_release_is_out():
    out = {"pkg/1.0": {"vulnerabilities": [dict(ENTRY, fixed_in=["1.1"])]},
           "pkg": {"info": {"version": "1.1"}, "releases": {"1.0": [{}], "1.1": [{}]}}}
    assert "fixed in pkg 1.1" in audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index(out))


def test_an_exception_is_overdue_once_the_newest_release_is_not_listed():
    newer = {"pkg": {"info": {"version": "1.1"}, "releases": {"1.0": [{}], "1.1": [{}]}}, "pkg/1.1": {"vulnerabilities": []}}
    said = audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index(newer))
    # the index lists what is affected, not what is fixed: the release has to be looked at before the exception goes
    assert "pkg 1.1 is out and not listed" in said and "check that it has the fix" in said


@pytest.mark.parametrize("entries", [[], [dict(ENTRY, withdrawn="2000-01-01T00:00:00Z")], [dict(ENTRY, id="GHSA-zzzz-zzzz-zzzz", aliases=[])]])
def test_an_exception_is_overdue_once_the_advisory_is_gone(entries):
    assert "no longer listed for pkg==1.0" in audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg==1.0", index({"pkg/1.0": {"vulnerabilities": entries}}))


def test_a_row_without_a_pin_is_reported_before_anything_is_fetched():
    def no_fetch(path):
        pytest.fail(f"nothing may be fetched for a malformed pin, but {path} was")

    assert "is not a pin" in audit.overdue("GHSA-aaaa-bbbb-cccc", "pkg 1.0 ../x", no_fetch)


def test_the_index_is_asked_again_before_giving_up(monkeypatch):
    answers = [http.client.IncompleteRead(b"half"), TimeoutError("slow"), io.BytesIO(b'{"info": {}}')]
    waits: list[float] = []

    def flaky(request, timeout):
        answer = answers.pop(0)
        if isinstance(answer, Exception):
            raise answer
        return answer

    monkeypatch.setattr(audit.urllib.request, "urlopen", flaky)
    monkeypatch.setattr("time.sleep", waits.append)
    assert audit.fetch("pkg") == {"info": {}}
    assert answers == [] and len(waits) == 2


def test_an_index_that_cannot_be_read_is_reported_with_the_address(monkeypatch, tmp_path, capsys):
    asked: list[str] = []

    def unreachable(request, timeout):
        asked.append(request.full_url)
        raise urllib.error.URLError("no route")

    monkeypatch.setattr(audit.urllib.request, "urlopen", unreachable)
    monkeypatch.setattr("time.sleep", lambda seconds: None)
    with pytest.raises(OSError, match="https://pypi.org/pypi/pkg/1.0/json: .*no route"):
        audit.fetch("pkg/1.0")
    assert asked == ["https://pypi.org/pypi/pkg/1.0/json"] * 3
    guide = tmp_path / "CONTRIBUTING.md"
    guide.write_text("| GHSA-aaaa-bbbb-cccc | `pkg==1.0` | The tools never call it. |\n", encoding="utf-8")
    monkeypatch.setattr(audit, "GUIDE", guide)
    assert audit.main() == 1
    assert "could not be asked about pkg==1.0 (OSError: https://pypi.org/pypi/pkg/1.0/json" in capsys.readouterr().out
    # an answer in a shape this script does not know is reported the same way, not as a traceback
    monkeypatch.setattr(audit, "fetch", index({"pkg": {"releases": {}}}))
    assert audit.main() == 1
    assert "could not be asked about pkg==1.0 (KeyError" in capsys.readouterr().out


@pytest.mark.parametrize("changes, table, code, said", [
    ({}, "| GHSA-aaaa-bbbb-cccc | `pkg==1.0` | The tools never call it. |\n", 0, "1 skipped, no release to move to yet"),
    ({"pkg/1.0": {"vulnerabilities": []}}, "| GHSA-aaaa-bbbb-cccc | `pkg==1.0` | The tools never call it. |\n", 1, "remove the exception"),
    ({}, "no table here\n", 0, "the audit skips nothing"),
])
def test_the_script_fails_only_for_an_overdue_exception(monkeypatch, tmp_path, capsys, changes, table, code, said):
    guide = tmp_path / "CONTRIBUTING.md"
    guide.write_text(table, encoding="utf-8")
    monkeypatch.setattr(audit, "GUIDE", guide)
    monkeypatch.setattr(audit, "fetch", index(changes))
    assert audit.main() == code
    assert said in capsys.readouterr().out
