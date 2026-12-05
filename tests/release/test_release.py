# SPDX-License-Identifier: AGPL-3.0-only
"""Release preconditions and provenance; never export a player."""
import importlib.util
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location('zenogias_release', Path(__file__).resolve().parents[2] / 'packaging/release.py')
release_module = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(release_module)


class ReleasePreflightTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(dir=os.environ.get('TMPDIR'))
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        (self.root / 'global.json').write_text(json.dumps({'sdk': {'version': '10.0.403', 'rollForward': 'latestPatch'}}))
        self.release = release_module.DesktopRelease.__new__(release_module.DesktopRelease)
        self.release.root = self.root
        self.release.cache = self.root / 'cache'
        self.release.args = SimpleNamespace(target='windows-x64', version='development', output=str(self.root / 'player'))

    def tool(self, name):
        return '/tools/' + name

    def resolver(self, command, **kwargs):
        self.assertEqual(Path(kwargs['cwd']), self.root)
        self.assertEqual(command[1:], ['--version'])
        return subprocess.CompletedProcess(command, 0, '10.0.403\n', '')

    def test_reports_all_missing_windows_requirements_before_prepare_or_output(self):
        with patch.object(release_module.platform, 'system', return_value='Windows'), \
             patch.object(release_module.shutil, 'which', return_value=None), \
             patch.object(self.release, 'prepare') as prepare:
            with self.assertRaises(RuntimeError) as failure:
                self.release.build()
        message = str(failure.exception)
        for expected in ('10.0.403', 'dotnet'):
            self.assertIn(expected, message)
        prepare.assert_not_called()
        self.assertFalse(Path(self.release.args.output).exists())

    def test_sdk_resolver_enforces_global_json_and_reports_installed_versions(self):
        def incompatible(command, **kwargs):
            self.assertEqual(Path(kwargs['cwd']), self.root)
            return subprocess.CompletedProcess(command, 1 if command[-1] == '--version' else 0,
                                             '' if command[-1] == '--version' else '8.0.421 [SDKs]\n10.0.301 [SDKs]\n', '')
        with patch.object(release_module.platform, 'system', return_value='Windows'), \
             patch.object(release_module.shutil, 'which', side_effect=self.tool), \
             patch.object(release_module.subprocess, 'run', side_effect=incompatible):
            with self.assertRaisesRegex(RuntimeError, r'10\.0\.403.*8\.0\.421, 10\.0\.301'):
                self.release.preflight(managed=True)

    def test_zip_sources_do_not_require_git_and_record_unknown_provenance(self):
        with patch.object(release_module.platform, 'system', return_value='Windows'), \
             patch.object(release_module.shutil, 'which', return_value=None) as which, \
             patch.object(release_module.subprocess, 'run') as run:
            identity = self.release.preflight(source=True)
        self.assertEqual(identity, {'game_source': 'archive', 'game_commit': None, 'game_worktree_dirty': None})
        self.assertFalse([call for call in which.call_args_list if 'git' in str(call)])

    def test_a_build_on_the_wrong_host_is_refused(self):
        with patch.object(release_module.platform, 'system', return_value='Linux'):
            with self.assertRaisesRegex(RuntimeError, 'native host'):
                self.release.preflight()

    def test_mobile_targets_require_their_supported_hosts(self):
        self.release.args.target = 'android-arm64'
        with patch.object(release_module.platform, 'system', return_value='Linux'):
            self.release.preflight()
        with patch.object(release_module.platform, 'system', return_value='Darwin'):
            with self.assertRaisesRegex(RuntimeError, 'native host'):
                self.release.preflight()
        self.release.args.target = 'ios-arm64'
        with patch.object(release_module.platform, 'system', return_value='Darwin'):
            self.release.preflight()
        with patch.object(release_module.platform, 'system', return_value='Linux'):
            with self.assertRaisesRegex(RuntimeError, 'native host'):
                self.release.preflight()

    def test_a_unsafe_archive_path_is_refused(self):
        archive = self.root / 'bad.zip'
        import zipfile
        with zipfile.ZipFile(archive, 'w') as packed:
            packed.writestr('../escape.txt', 'nope')
        with self.assertRaisesRegex(RuntimeError, 'Unsafe archive path'):
            self.release.unzip(archive, self.root / 'out')


class ArchiveSafetyTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(dir=os.environ.get('TMPDIR'))
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.release = release_module.DesktopRelease.__new__(release_module.DesktopRelease)
        self.release.root = self.root
        self.release.cache = self.root

    def test_the_prefix_selects_only_its_own_entries(self):
        import zipfile
        archive = self.root / 'sdk.zip'
        with zipfile.ZipFile(archive, 'w') as packed:
            packed.writestr('editor/Godot_v4.7.2-stable_mono_linux.x86_64', 'binary')
            packed.writestr('managed/Release/WolEngine.dll', 'assembly')
            packed.writestr('other/file.txt', 'ignored')
        destination = self.root / 'qualified'
        self.release.unzip(archive, destination, prefix='editor/')
        self.assertTrue((destination / 'Godot_v4.7.2-stable_mono_linux.x86_64').is_file())
        self.assertFalse((destination / 'managed').exists())
        self.assertFalse((destination / 'other').exists())


if __name__ == '__main__':
    unittest.main()
