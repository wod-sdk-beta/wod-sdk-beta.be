"""Exercise propagation, transport failures and the shared timeout without GitHub."""

import os
from pathlib import Path
import subprocess
import tempfile
import time
import unittest


SCRIPT = Path(__file__).with_name("verify-published-packages.sh")
VERSION = "10.0.56-beta"
IDS = [
    "WoD.Sdk.Beta.Be",
    "WoD.Sdk.Beta.Be.Abstractions",
    "WoD.Sdk.Beta.Be.Data.Abstractions",
    "WoD.Sdk.Beta.Be.Data.Migrations.Cli",
    "WoD.Sdk.Beta.Be.Testing",
    "WoD.Sdk.Beta.Be.Testing.Data",
    "WoD.Sdk.Beta.Be.Testing.Integrations",
    "WoD.Sdk.Beta.Be.Testing.Messaging",
]
# The probe's "delayed" mode lists only older versions once for these ids.
DELAYED = [package for package in IDS if package.endswith(("Abstractions", "Messaging"))]


class PublicationVerifierTests(unittest.TestCase):
    def run_probe(self, mode, timeout="3", version=VERSION):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            gh = root / "gh"
            gh.write_text("""#!/usr/bin/env python3
import os, pathlib, sys
root = pathlib.Path(os.environ['PROBE_STATE'])
# argv: api /orgs/<org>/packages/nuget/<id>/versions?per_page=100 --jq .[].name
package = sys.argv[2].split('/')[5]
counter = root / package
attempt = int(counter.read_text()) + 1 if counter.exists() else 1
counter.write_text(str(attempt))
with (root / 'requests').open('a') as log:
    log.write(package + '\\n')
mode = os.environ['PROBE_MODE']
if mode == 'transport' and attempt == 1:
    print('gh: connection reset', file=sys.stderr)
    sys.exit(1)
if mode == 'missing':
    print('gh: Package not found. (HTTP 404)', file=sys.stderr)
    sys.exit(1)
delayed = package.endswith(('Abstractions', 'Messaging')) and attempt == 1
if mode == 'delayed' and delayed:
    print('10.0.55-beta')
else:
    print(os.environ['PROBE_VERSION'])
    print('10.0.55-beta')
""")
            gh.chmod(0o755)
            start = time.monotonic()
            result = subprocess.run(
                ["bash", str(SCRIPT), version, timeout, "1"],
                env={**os.environ, "PATH": f"{root}:{os.environ['PATH']}",
                     "PROBE_STATE": str(root), "PROBE_MODE": mode, "PROBE_VERSION": VERSION},
                text=True, capture_output=True, timeout=10,
            )
            requests = root / "requests"
            return result, requests.read_text().splitlines() if requests.exists() else [], time.monotonic() - start

    def test_all_available(self):
        result, requests, _ = self.run_probe("available")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(requests, IDS)

    def test_only_missing_packages_are_polled_again(self):
        result, requests, _ = self.run_probe("delayed", timeout="5")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(requests, IDS + DELAYED)
        self.assertIn("Pending packages: " + " ".join(DELAYED), result.stdout)

    def test_transport_errors_can_recover(self):
        result, requests, _ = self.run_probe("transport", timeout="5")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(requests, IDS + IDS)
        self.assertIn("Unavailable: " + IDS[0] + " " + VERSION + " (gh 1)", result.stdout)

    def test_timeout_reports_every_unverified_package(self):
        result, _, elapsed = self.run_probe("missing", timeout="1")
        self.assertEqual(result.returncode, 1)
        for package in IDS:
            self.assertIn("Unverified: " + package, result.stderr)
        self.assertLess(elapsed, 3)

    def test_invalid_arguments_fail_without_network(self):
        for version, timeout in [("10.0.56", "3"), (VERSION, "0"), (VERSION, "-1")]:
            with self.subTest(version=version, timeout=timeout):
                result, requests, _ = self.run_probe("available", timeout, version)
                self.assertEqual(result.returncode, 2)
                self.assertEqual(requests, [])


if __name__ == "__main__":
    unittest.main()
