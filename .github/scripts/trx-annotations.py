"""Turns failed tests in .trx files into GitHub annotations (::error) and a step summary table.

Usage: python .github/scripts/trx-annotations.py <results-dir> [<max-annotations>]
Annotations are readable without signing in, unlike job logs.
"""
import glob
import os
import sys
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def escape(text: str) -> str:
    return text.replace("%", "%25").replace("\r", "").replace("\n", "%0A")


def prop(text: str) -> str:
    return escape(text).replace(":", "%3A").replace(",", "%2C")


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")  # Windows runners default to a code page
    results_dir = sys.argv[1] if len(sys.argv) > 1 else "test-results"
    limit = int(sys.argv[2]) if len(sys.argv) > 2 else 10  # GitHub keeps 10 error annotations per step
    failed = []
    for path in sorted(glob.glob(os.path.join(results_dir, "**", "*.trx"), recursive=True)):
        root = ET.parse(path).getroot()
        for result in root.iterfind(".//t:UnitTestResult", NS):
            if result.get("outcome") != "Failed":
                continue
            message = result.findtext(".//t:ErrorInfo/t:Message", default="", namespaces=NS).strip()
            stack = result.findtext(".//t:ErrorInfo/t:StackTrace", default="", namespaces=NS).strip()
            failed.append((os.path.basename(path), result.get("testName", "?"), message, stack))

    for trx, name, message, stack in failed[:limit]:
        body = f"{message}\n\n{chr(10).join(stack.splitlines()[:8])}"[:3000]
        print(f"::error title={prop(name[:200])}::{escape(trx)}%0A{escape(body)}")
    if len(failed) > limit:
        print(f"::error::{len(failed) - limit} more failed test(s) not annotated; see the test-results artifact")

    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary and failed:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(f"### {len(failed)} failed test(s)\n\n| Results | Test | Message |\n|---|---|---|\n")
            for trx, name, message, _ in failed:
                first = (message.splitlines() or [""])[0].replace("|", "\\|")[:200]
                f.write(f"| {trx} | `{name}` | {first} |\n")
    print(f"{len(failed)} failed test(s)")


if __name__ == "__main__":
    main()
