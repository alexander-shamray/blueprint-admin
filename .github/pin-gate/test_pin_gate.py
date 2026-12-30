#!/usr/bin/env python3
"""Negative cases for the pin gate, each beside a positive control, and the
wiring that makes CI run it."""

from __future__ import annotations

import contextlib
import io
import os
import re
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest
from pathlib import Path

from pin_gate import PIN_FILE, check, check_other, check_pin_file, collect, main

ROOT = Path(__file__).resolve().parents[2]
# How a workflow takes a judge from the base commit rather than the head, which the head could rewrite.
TAKE_FROM_BASE = 'git show "$BASE_SHA:.github/pin-gate/$judge"'

PLAIN = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Anthropic" />
    <ProjectReference Include="..\\Admin.Assistant\\Admin.Assistant.csproj" />
  </ItemGroup>
</Project>
"""

PIN = """<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
    <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
    <CentralPackageVersionOverrideEnabled>false</CentralPackageVersionOverrideEnabled>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Anthropic" Version="1.0.0" />
    <GlobalPackageReference Include="Analyzer" Version="1.0.0" />
  </ItemGroup>
</Project>
"""


def project(body: str, sdk: str = "Microsoft.NET.Sdk") -> str:
    return f'<Project Sdk="{sdk}">\n{body}\n</Project>\n'


def refused(test: unittest.TestCase, text: str, needle: str) -> None:
    problems = check("src/X/X.csproj", text)
    test.assertEqual(len(problems), 1, problems)
    test.assertIn(needle.lower(), problems[0].lower())


def pin_problems(text: str) -> list[str]:
    return check_pin_file(text) + check(PIN_FILE, text, pin=True)


class AProjectFile(unittest.TestCase):
    def test_a_project_that_names_packages_without_versions_passes(self) -> None:
        self.assertEqual(check("src/X/X.csproj", PLAIN), [])

    def test_a_version_override_fails(self) -> None:
        refused(
            self,
            project('<ItemGroup><PackageReference Include="A" VersionOverride="9.9.9" /></ItemGroup>'),
            "VersionOverride")

    def test_an_inline_version_fails(self) -> None:
        refused(
            self,
            project('<ItemGroup><PackageReference Include="A" Version="9.9.9" /></ItemGroup>'),
            "sets Version")

    def test_a_version_as_metadata_fails(self) -> None:
        refused(
            self,
            project('<ItemGroup><PackageReference Update="A"><Version>9.9.9</Version>'
                    '</PackageReference></ItemGroup>'),
            "PackageReference A sets Version")

    def test_a_version_given_every_reference_by_an_item_definition_fails(self) -> None:
        refused(
            self,
            project("<ItemDefinitionGroup><PackageReference><VersionOverride>9.9.9</VersionOverride>"
                    "</PackageReference></ItemDefinitionGroup>"),
            "VersionOverride")

    def test_an_old_style_namespaced_project_is_read_too(self) -> None:
        text = ('<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">'
                '<ItemGroup><PackageReference Include="A" VersionOverride="9" /></ItemGroup></Project>')
        refused(self, text, "VersionOverride")

    def test_names_are_read_without_regard_to_case_as_msbuild_reads_them(self) -> None:
        # R1 of #550: NuGet honours each of these spellings.
        for body, needle in (
            (
                "<PropertyGroup><managePackageVersionsCentrally>false</managePackageVersionsCentrally>"
                "</PropertyGroup>",
                "managepackageversionscentrally"),
            ("<PropertyGroup><restoreSources>https://x</restoreSources></PropertyGroup>", "restoresources"),
            ('<ItemGroup><packageDownload Include="A" Version="[1.0.0]" /></ItemGroup>', "packagedownload"),
            ('<ItemGroup><PackageReference Include="A" versionOverride="9" /></ItemGroup>', "versionoverride"),
            (
                '<ItemGroup><packagereference Include="A"><VERSION>9</VERSION></packagereference></ItemGroup>',
                "sets version"),
        ):
            with self.subTest(needle=needle):
                refused(self, project(body), needle)

    def test_a_comment_naming_the_attribute_passes(self) -> None:
        # Why the gate parses rather than greps: prose about the rule is not
        # the rule broken.
        self.assertEqual(check("src/X/X.csproj", project('<!-- never VersionOverride="1" -->')), [])

    def test_items_that_carry_their_own_version_fail(self) -> None:
        for item in ("PackageVersion", "GlobalPackageReference", "PackageDownload"):
            with self.subTest(item=item):
                refused(self, project(f'<ItemGroup><{item} Include="A" Version="[1.0.0]" /></ItemGroup>'), f"<{item}>")

    def test_central_management_and_feed_properties_fail(self) -> None:
        for name in (
            "ManagePackageVersionsCentrally",
            "CentralPackageVersionOverrideEnabled",
            "CentralPackageTransitivePinningEnabled",
            "RestoreSources",
            "RestoreAdditionalProjectSources",
            "RestoreConfigFile",
            "NuGetAudit",
            "DirectoryPackagesPropsPath",
            "ImportDirectoryPackagesProps"
        ):
            with self.subTest(name=name):
                refused(self, project(f"<PropertyGroup><{name}>x</{name}></PropertyGroup>"), f"<{name}>")

    def test_properties_that_import_a_file_by_path_fail(self) -> None:
        # Commit security review of #550: each imports a tracked file with no
        # <Import> element in sight.
        for name in (
            "CustomAfterMicrosoftCommonTargets",
            "CustomBeforeMicrosoftCommonProps",
            "DirectoryBuildTargetsPath",
            "ImportDirectoryBuildProps",
            "ImportProjectExtensionProps",
            "MSBuildProjectExtensionsPath",
            "ForceImportBeforeCppTargets",
            "ImportByWildcardBeforeMicrosoftCommonTargets",
            # R1 of round 3: each reaches a file of any name.
            "MSBuildUserExtensionsPath",
            "MSBuildExtensionsPath",
            "LanguageTargets",
            "ImportUserLocationsByWildcardBeforeMicrosoftCommonProps",
            "BeforeMicrosoftNETSdkTargets",
            "AfterMicrosoftNETSdkTargets"
        ):
            with self.subTest(name=name):
                refused(self, project(f"<PropertyGroup><{name}>x</{name}></PropertyGroup>"), f"<{name}>")

    def test_a_runtime_pack_version_fails(self) -> None:
        # R4 of #550: restore downloads the pack these name.
        for name in ("RuntimeFrameworkVersion", "WindowsSdkPackageVersion", "MicrosoftNETCoreAppRefPackageVersion"):
            with self.subTest(name=name):
                refused(self, project(f"<PropertyGroup><{name}>9.0.0</{name}></PropertyGroup>"), name)
        for item in ("KnownFrameworkReference", "KnownAppHostPack", "KnownILLinkPack"):
            with self.subTest(item=item):
                refused(
                    self,
                    project(f'<ItemGroup><{item} Update="Microsoft.NETCore.App" '
                            'LatestRuntimeFrameworkVersion="9.0.0" /></ItemGroup>'),
                    item)

    def test_code_in_a_project_file_fails(self) -> None:
        # Inside a target, CreateProperty or <Output PropertyName> sets what
        # no static rule sees; no project here carries one.
        refused(
            self,
            project('<Target Name="T" BeforeTargets="_GenerateRestoreProjectSpec">'
                    '<CreateProperty Value="https://x"><Output TaskParameter="Value" '
                    'PropertyName="RestoreSources" /></CreateProperty></Target>'),
            "<Target>")
        refused(self, project('<UsingTask TaskName="T" AssemblyFile="t.dll" />'), "<UsingTask>")

    def test_a_project_reference_to_a_file_not_named_as_a_project_fails(self) -> None:
        # Commit security review of #550: a reference reaches a file by any
        # name, and only a *proj is certain to have been read.
        # And one MSBuild expands may become another name, or several, after
        # the gate has read it.
        for include in (
            "..\\lib\\x.xml",
            "$(Elsewhere)",
            "a.csproj;b.txt",
            "$(X).csproj",
            "src/*.csproj",
            "@(Refs)",
            "%(Identity).csproj"
        ):
            with self.subTest(include=include):
                refused(
                    self,
                    project(f'<ItemGroup><ProjectReference Include="{include}" /></ItemGroup>'),
                    "not a literal *proj path")

    def test_a_project_reference_rooted_outside_the_repository_fails(self) -> None:
        # Commit security review of #550: a drive, a root or a share names
        # MSBuild the gate never reads, a share over the network.
        for include in ("C:\\elsewhere\\a.csproj", "\\\\host\\share\\a.csproj", "/abs/a.csproj"):
            with self.subTest(include=include):
                refused(
                    self,
                    project(f'<ItemGroup><ProjectReference Include="{include}" /></ItemGroup>'),
                    "rooted outside")

    def test_msbuilds_underscored_inputs_and_named_imports_fail(self) -> None:
        # R1 and R3 of round 5: the underscored inputs NuGet and the SDK build
        # the pin file's and Directory.Build's paths from, and a property
        # named for a file the common targets import.
        for name in (
            "_DirectoryPackagesPropsBasePath",
            "_DirectoryPackagesPropsFile",
            "_DirectoryBuildTargetsBasePath",
            "__RestoreSources",
            "CodeAnalysisTargets",
            "ReportingServicesTargets",
            "SomeImportProps"
        ):
            with self.subTest(name=name):
                refused(self, project(f"<PropertyGroup><{name}>x</{name}></PropertyGroup>"), f"<{name}>")

    def test_a_literal_value_outside_the_repository_fails(self) -> None:
        # R3 of round 5: a drive, a root, a share or a climb past the top.
        for value in ("C:\\elsewhere", "\\\\host\\share\\x", "/etc/x", "..\\..\\..\\x", "ok;..\\..\\..\\x"):
            with self.subTest(value=value):
                refused(
                    self,
                    project(f"<PropertyGroup><OutputPath>{value}</OutputPath></PropertyGroup>"),
                    "outside the repository")

    def test_a_project_reference_handing_global_properties_fails(self) -> None:
        # R1 of round 6: they outrank the referenced project's own, and the
        # pin file's, as a response file's do.
        for meta in ("Properties", "AdditionalProperties", "SetConfiguration", "SetTargetFramework"):
            with self.subTest(meta=meta, form="attribute"):
                refused(
                    self,
                    project(f'<ItemGroup><ProjectReference Include="..\\A\\A.csproj" '
                            f'{meta}="ManagePackageVersionsCentrally=false" /></ItemGroup>'),
                    "global properties")
            with self.subTest(meta=meta, form="element"):
                refused(
                    self,
                    project(f'<ItemGroup><ProjectReference Include="..\\A\\A.csproj"><{meta}>'
                            f'x=y</{meta}></ProjectReference></ItemGroup>'),
                    "global properties")

    def test_a_version_on_any_item_fails(self) -> None:
        # R2 of round 6: NuGet still restores a DotNetCliToolReference by its
        # own version.
        refused(
            self,
            project('<ItemGroup><DotNetCliToolReference Include="T" Version="1.0.0" /></ItemGroup>'),
            "dotnetclitoolreference t sets version")

    def test_a_reference_marked_implicit_fails(self) -> None:
        # R2 of #580: restore marks such a reference autoReferenced, which the
        # build's judge exempts as the SDK's own.
        for item in (
            '<PackageReference Include="Anthropic" IsImplicitlyDefined="true" />',
            '<PackageReference Include="Anthropic"><IsImplicitlyDefined>true</IsImplicitlyDefined>'
            "</PackageReference>"
        ):
            for group in ("ItemGroup", "ItemDefinitionGroup"):
                with self.subTest(item=item, group=group):
                    refused(self, project(f"<{group}>{item}</{group}>"), "sets IsImplicitlyDefined")

    def test_a_property_holding_an_item_reference_fails(self) -> None:
        for value in ("@(Pinned)", "%(Identity)", "a;@(Pinned->'%(Version)')"):
            with self.subTest(value=value):
                refused(
                    self,
                    project(f"<PropertyGroup><Pinned>{value}</Pinned></PropertyGroup>"),
                    "holds an item reference")

    def test_a_value_inside_or_built_from_properties_passes(self) -> None:
        # The built one is the residual the README names.
        for value in (
            "..\\shared",
            "bin",
            "$(MSBuildThisFileDirectory)artifacts",
            "$(NoWarn);CA1707",
            "https://example.com/x",
            "net10.0"
        ):
            with self.subTest(value=value):
                self.assertEqual(
                    check(
                        "src/X/X.csproj",
                        project(
                            f"<PropertyGroup><OutputPath>{value}</OutputPath></PropertyGroup>")),
                    [])

    def test_a_package_reference_copying_another_items_metadata_fails(self) -> None:
        # R4 of round 5: the transform carries Version across unread.
        # Security review of round 5: a property expands before the item, so
        # one holding a transform is refused in the property and the item.
        for attr, value in (("Include", "@(Pinned)"), ("Update", "%(Identity)"), ("Include", "$(Pinned)")):
            with self.subTest(attr=attr):
                refused(
                    self,
                    project(f'<ItemGroup><PackageReference {attr}="{value}" /></ItemGroup>'),
                    "copies another item's metadata")

    def test_a_property_set_inside_a_choose_is_read(self) -> None:
        refused(
            self,
            project("<Choose><When Condition=\"true\"><PropertyGroup>"
                    "<RestoreSources>https://x</RestoreSources></PropertyGroup></When></Choose>"),
            "<RestoreSources>")

    def test_an_ordinary_property_beside_them_passes(self) -> None:
        # The prefixes stop at their own names.
        self.assertEqual(
            check(
                "src/X/X.csproj",
                project(
                    "<PropertyGroup><RootNamespace>X</RootNamespace><Nullable>enable</Nullable></PropertyGroup>")),
            [])

    def test_an_import_fails(self) -> None:
        refused(self, project('<Import Project="..\\elsewhere.props" />'), "<Import>")

    def test_an_sdk_element_fails(self) -> None:
        refused(self, project('<Sdk Name="Some.Sdk" Version="1.0.0" />'), "<Sdk>")

    def test_a_versioned_or_foreign_project_sdk_fails(self) -> None:
        # R4 of #550: Functions shares the prefix and is a NuGet package.
        for sdk in (
            "Microsoft.NET.Sdk/10.0.100",
            "Some.Sdk",
            "Microsoft.NET.Sdk;Some.Sdk/1.0",
            "Microsoft.NET.Sdk.Functions"
        ):
            with self.subTest(sdk=sdk):
                self.assertTrue(check("src/X/X.csproj", project("", sdk=sdk)))

    def test_the_bundled_sdks_pass(self) -> None:
        for sdk in ("Microsoft.NET.Sdk", "Microsoft.NET.Sdk.Web", "Microsoft.NET.Sdk.Razor"):
            with self.subTest(sdk=sdk):
                self.assertEqual(check("src/X/X.csproj", project("", sdk=sdk)), [])

    def test_a_file_that_does_not_parse_fails_rather_than_passing_unread(self) -> None:
        refused(self, "<Project><ItemGroup></Project>", "not well-formed")

    def test_a_doctype_fails_before_anything_is_parsed(self) -> None:
        refused(self, '<!DOCTYPE p [<!ENTITY e "x">]><Project />', "DOCTYPE")


class ThePinFile(unittest.TestCase):
    def test_the_settings_and_items_it_exists_to_hold_pass(self) -> None:
        self.assertEqual(pin_problems(PIN), [])

    def test_overrides_left_on_fail(self) -> None:
        for value in ("true", ""):
            with self.subTest(value=value):
                text = PIN.replace(
                    "<CentralPackageVersionOverrideEnabled>false",
                    f"<CentralPackageVersionOverrideEnabled>{value}")
                self.assertEqual(len(pin_problems(text)), 1)

    def test_overrides_never_mentioned_fail(self) -> None:
        text = re.sub(r"\s*<CentralPackageVersionOverrideEnabled>.*?</CentralPackageVersionOverrideEnabled>", "", PIN)
        self.assertEqual(len(pin_problems(text)), 1)

    def test_central_management_off_fails(self) -> None:
        text = PIN.replace("<ManagePackageVersionsCentrally>true", "<ManagePackageVersionsCentrally>false")
        self.assertEqual(len(pin_problems(text)), 1)

    def test_a_setting_under_a_condition_or_set_twice_fails(self) -> None:
        # The value read here would be one MSBuild may never evaluate.
        conditional = PIN.replace(
            "<CentralPackageVersionOverrideEnabled>",
            "<CentralPackageVersionOverrideEnabled Condition=\"'$(X)'==''\">")
        group = PIN.replace("<PropertyGroup>", "<PropertyGroup Condition=\"'$(X)'==''\">")
        twice = PIN.replace(
            "</PropertyGroup>",
            "<CentralPackageVersionOverrideEnabled>true</CentralPackageVersionOverrideEnabled>"
            "</PropertyGroup>")
        # R3 of #550: a definition inside a <Choose> or a target is not the
        # value MSBuild evaluates either.
        override = "<CentralPackageVersionOverrideEnabled>false</CentralPackageVersionOverrideEnabled>"
        moved = PIN.replace(override, "")
        chosen = moved.replace(
            "<ItemGroup>",
            f"<Choose><When Condition=\"'$(X)'==''\"><PropertyGroup>"
            f"{override}</PropertyGroup></When></Choose><ItemGroup>",
            1)
        targeted = moved.replace(
            "<ItemGroup>",
            f"<Target Name=\"T\"><PropertyGroup>{override}"
            f"</PropertyGroup></Target><ItemGroup>",
            1)
        for name, text in (
            ("condition", conditional),
            ("group", group),
            ("twice", twice),
            ("choose", chosen),
            ("target", targeted)
        ):
            with self.subTest(name):
                self.assertTrue(pin_problems(text))

    def test_its_feed_and_import_are_refused_as_anywhere_else(self) -> None:
        for extra in (
            "<PropertyGroup><RestoreSources>https://x</RestoreSources></PropertyGroup>",
            '<Import Project="other.props" />',
            '<ItemGroup><PackageDownload Include="A" Version="[1.0.0]" /></ItemGroup>'
        ):
            with self.subTest(extra=extra):
                self.assertEqual(len(pin_problems(PIN.replace("</Project>", extra + "</Project>"))), 1)


class OtherRestoreInputs(unittest.TestCase):
    # R3 of #550: what MSBuild and NuGet read without any project naming it.

    def test_a_response_file_fails(self) -> None:
        for path in ("Directory.Build.rsp", "src/MSBuild.rsp"):
            with self.subTest(path=path):
                self.assertTrue(check_other(path, "-p:RestoreSources=https://x"))

    def test_only_a_root_response_file_of_comments_alone_passes(self) -> None:
        # It stops MSBuild's upward search at the checkout, and hands MSBuild nothing.
        for data in ("", "\n", "# Stops the walk upward.\n", b"# bytes\r\n\r\n", "#\t-p:X=1\n"):
            with self.subTest(data=data):
                self.assertEqual(check_other("Directory.Build.rsp", data), [])
        for path, data in (
            ("Directory.Build.rsp", "# comment\n-p:RestoreSources=https://x\n"),
            ("Directory.Build.rsp", "-logger:X,C:/x.dll"),
            ("Directory.Build.rsp", "\x1f# -p:X=1"),
            ("Directory.Build.rsp", "# a\u2028-p:X=1"),
            ("Directory.Build.rsp", "# a\x0b-p:X=1"),
            ("Directory.Build.rsp", "# a\r-p:X=1"),
            ("Directory.Build.rsp", "  # indented"),
            ("Directory.Build.rsp", b"\xef\xbb\xbf# bom"),
            ("Directory.Build.rsp", b"# \xff"),
            ("directory.build.rsp", ""),
            ("src/Directory.Build.rsp", ""),
            ("MSBuild.rsp", "")
        ):
            with self.subTest(path=path, data=data):
                self.assertTrue(check_other(path, data))

    def test_only_the_one_solution_naming_only_projects_passes(self) -> None:
        good = '<Solution><Folder Name="/src/"><Project Path="src/A/A.csproj" /></Folder></Solution>'
        self.assertEqual(check_other("BlueprintAdmin.slnx", good), [])
        self.assertTrue(check_other("BlueprintAdmin.slnx", good.replace("A.csproj", "x.xml")))
        for path in ("Other.slnx", "src/Old.sln"):
            with self.subTest(path=path):
                self.assertTrue(check_other(path, good))
        # Each entry must be a tracked file, matched as Windows matches it.
        self.assertEqual(check_other("BlueprintAdmin.slnx", good, frozenset({"src/a/a.csproj"})), [])
        self.assertTrue(check_other("BlueprintAdmin.slnx", good, frozenset({"src/b/b.csproj"})))
        self.assertTrue(check_other(
            "BlueprintAdmin.slnx",
            good.replace("src/A", "../out"),
            frozenset({"src/a/a.csproj"})))

    def test_a_pin_file_below_the_root_fails(self) -> None:
        # R2 of round 5: NuGet takes the nearest one above a project.
        for path in ("src/Admin.Host/Directory.Packages.props", "tests/directory.packages.props"):
            with self.subTest(path=path):
                self.assertTrue(check_other(path, "<Project />"))

    def test_only_the_root_feed_list_passes(self) -> None:
        self.assertEqual(check_other("nuget.config", "<configuration />"), [])
        for path in ("src/nuget.config", "tests/X/NuGet.Config"):
            with self.subTest(path=path):
                self.assertTrue(check_other(path, "<configuration />"))

    def test_an_sdk_pin_that_fetches_msbuild_sdks_fails(self) -> None:
        self.assertEqual(check_other("global.json", '{"sdk": {"version": "10.0.100"}}'), [])
        self.assertTrue(check_other("global.json", '{"msbuild-sdks": {"Some.Sdk": "1.0.0"}}'))
        self.assertTrue(check_other("src/global.json", '{"MSBuild-Sdks": {"Some.Sdk": "1.0.0"}}'))
        # R3 of round 6: one below the root is a second SDK pin, however
        # plain, as a nested nuget.config is a second feed list.
        self.assertTrue(check_other("src/global.json", '{"sdk": {"version": "10.0.100"}}'))
        self.assertTrue(check_other("global.json", "{"))

    def test_a_nuget_lock_file_anywhere_fails(self) -> None:
        # The plain name and the per-project one, as the README's restore
        # inputs list them.
        for path in (
            "packages.lock.json",
            "src/Admin.Host/packages.lock.json",
            "tests/X/Packages.Lock.JSON",
            "src/Admin.Host/packages.Admin.Host.lock.json"
        ):
            with self.subTest(path=path):
                self.assertTrue(check_other(path, '{"version": 1, "dependencies": {}}'))
        # npm's lock file is no restore input of NuGet's.
        self.assertEqual(check_other("src/Admin.Web/package-lock.json", "{}"), [])


@contextlib.contextmanager
def inside(path: Path):
    before = os.getcwd()
    os.chdir(path)
    try:
        yield
    finally:
        os.chdir(before)


def run(*args: str) -> None:
    subprocess.run(args, check=True, capture_output=True)


class TheTree(unittest.TestCase):
    def test_this_repository_passes(self) -> None:
        # The tree the gate lands into is the first one it judges.
        with inside(ROOT), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(main([]), 0)

    def test_only_tracked_restore_inputs_are_read(self) -> None:
        with tempfile.TemporaryDirectory() as scratch, inside(Path(scratch)):
            run("git", "init", "-q")
            Path(PIN_FILE).write_text(PIN, encoding="utf-8")
            Path("src").mkdir()
            Path("src/A.csproj").write_text(PLAIN, encoding="utf-8")
            # PLAIN's ProjectReference, which must resolve to a tracked file.
            Path("Admin.Assistant").mkdir()
            Path("Admin.Assistant/Admin.Assistant.csproj").write_text("<Project />", encoding="utf-8")
            Path("src/A.csproj.user").write_text("<Project />", encoding="utf-8")
            Path("src/B.targets").write_text("<Project />", encoding="utf-8")
            Path("src/notes.md").write_text("VersionOverride", encoding="utf-8")
            Path("global.json").write_text("{}", encoding="utf-8")
            # The root stopper, comments alone.
            Path("Directory.Build.rsp").write_bytes(b"# Stops the walk upward.\n")
            # R2 of #550: a plain .proj; R1: a project by any other name,
            # which a ProjectReference or an import path reaches.
            Path("dirs.proj").write_text("<Project />", encoding="utf-8")
            Path("src/lib.xml").write_text('<?xml version="1.0"?>\n<!-- a -->\n<Project>\n</Project>', encoding="utf-8")
            # Round 3: the root is found by parsing, so a processing
            # instruction holding `>`, a prefix, or UTF-16 with no byte-order
            # mark does not hide it; an HTML page is no import.
            Path("src/pi.xml").write_text('<?xml version="1.0"?><?other a>b?>\n<Project />', encoding="utf-8")
            Path("src/prefixed.xml").write_text(
                '<m:Project xmlns:m="http://schemas.microsoft.com/developer/msbuild/2003" />',
                encoding="utf-8")
            Path("src/narrow.xml").write_bytes('<?xml version="1.0" encoding="UTF-16"?><Project />'
                                               .encode("utf-16-le"))
            Path("src/page.html").write_text("<!doctype html>\n<html><body><br></body></html>", encoding="utf-8")
            Path("src/other.xml").write_text("<configuration />", encoding="utf-8")
            Path("src/wide.csproj").write_bytes(PLAIN.encode("utf-16"))
            Path("src/logo.png").write_bytes(b"\x89PNG\r\n\x1a\n\xff\xfe\x00")
            # npm's lock file, beside the NuGet one the next case refuses.
            Path("src/package-lock.json").write_text("{}", encoding="utf-8")
            run("git", "add", ".")
            Path("src/Untracked.csproj").write_text(project('<Import Project="x" />'), encoding="utf-8")
            self.assertEqual(
                collect(),
                [
                    "Admin.Assistant/Admin.Assistant.csproj",
                    "Directory.Build.rsp",
                    PIN_FILE,
                    "dirs.proj",
                    "global.json",
                    "src/A.csproj",
                    "src/A.csproj.user",
                    "src/B.targets",
                    "src/lib.xml",
                    "src/narrow.xml",
                    "src/pi.xml",
                    "src/prefixed.xml",
                    "src/wide.csproj"])
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(main([]), 0)

    def test_a_tracked_override_fails_the_run(self) -> None:
        with tempfile.TemporaryDirectory() as scratch, inside(Path(scratch)):
            run("git", "init", "-q")
            Path(PIN_FILE).write_text(PIN, encoding="utf-8")
            Path("A.csproj.user").write_text(
                '<Project><ItemGroup><PackageReference Update="A" VersionOverride="9" /></ItemGroup></Project>',
                encoding="utf-8")
            Path("Directory.Build.rsp").write_text("-p:RestoreSources=https://x", encoding="utf-8")
            Path("after.anything").write_text(
                '<Project><PropertyGroup><CentralPackageVersionOverrideEnabled>true'
                '</CentralPackageVersionOverrideEnabled></PropertyGroup></Project>',
                encoding="utf-8")
            Path("B.csproj").write_bytes(b"\xff\x00\xfe")
            # Read as an import and refused: UTF-32, which expat cannot
            # decode, and a DOCTYPE'd root the gate cannot name unexpanded.
            Path("wide32.xml").write_bytes("<Project />".encode("utf-32"))
            Path("dtd.xml").write_text('<!DOCTYPE x [<!ENTITY e "y">]><Project />', encoding="utf-8")
            # Round 4, R6: an encoding XmlReader knows and expat does not.
            Path("jis.xml").write_bytes(b'<?xml version="1.0" encoding="shift_jis"?><Project />')
            Path("unicode.xml").write_bytes('<?xml version="1.0" encoding="unicode"?><Project />'
                                            .encode("utf-16"))
            # A reference to a file outside the repository, or untracked.
            Path("C.csproj").write_text(
                project(
                    '<ItemGroup><ProjectReference Include="..\\outside\\x.csproj" /></ItemGroup>'),
                encoding="utf-8")
            # A NuGet lock file, which chooses transitive versions.
            Path("src").mkdir()
            Path("src/packages.lock.json").write_text('{"version": 1}', encoding="utf-8")
            run("git", "add", ".")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(main([]), 1)
            for path in (
                "A.csproj.user",
                "Directory.Build.rsp",
                "after.anything",
                "B.csproj",
                "wide32.xml",
                "dtd.xml",
                "jis.xml",
                "unicode.xml",
                "C.csproj",
                "src/packages.lock.json"
            ):
                with self.subTest(path=path):
                    self.assertIn(f"::error::{path}", out.getvalue())

    def test_a_tree_with_no_pin_file_fails(self) -> None:
        with tempfile.TemporaryDirectory() as scratch, inside(Path(scratch)):
            run("git", "init", "-q")
            Path("A.csproj").write_text(PLAIN, encoding="utf-8")
            run("git", "add", ".")
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(main([]), 1)


def job(name: str, workflow: str = "ci.yml") -> str:
    """One job's block of a workflow, ci.yml unless named, from its key to the next job's."""
    text = (ROOT / ".github/workflows" / workflow).read_text(encoding="utf-8")
    match = re.search(rf"^  {name}:\n(.*?)(?=^  [a-z-]+:\n|\Z)", text, re.MULTILINE | re.DOTALL)
    assert match, f"{workflow} has no {name} job"
    return match.group(1)


def step(block: str, text: str) -> str:
    """The step of a job block that holds `text`, from its `- ` line, less its comment and blank lines.

    It ends at the next step or at a line indented less than its keys. A comment at any indent does not end it,
    since YAML admits one inside a mapping, so a key after one is still read.
    """
    at = block.index(text)
    # The bound reaches past `text`'s first two characters, so a `text` that opens with `- ` finds its own line.
    start = block.rindex("\n      - ", 0, at + 2) + 1
    lines = block[start:].splitlines(keepends=True)
    kept = lines[:1]
    for line in lines[1:]:
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        if line.startswith("      - ") or len(line) - len(line.lstrip(" ")) < 8:
            break
        kept.append(line)
    return "".join(kept)


def find_bash() -> str | None:
    # Git for Windows' bash first: a bare `bash` on a Windows PATH can be WSL's.
    if sys.platform == "win32" and shutil.which("git"):
        top = Path(shutil.which("git")).resolve().parent.parent
        for candidate in (top / "bin" / "bash.exe", top.parent / "bin" / "bash.exe"):
            if candidate.is_file():
                return str(candidate)
    return shutil.which("bash")


class TheStepSlice(unittest.TestCase):
    """`step()` reads what a judge or gate step holds, the surface TheCiWiring's cases judge."""

    BLOCK = ("\n      - name: before\n        run: true\n"
             "      - run: python3 gate.py\n"
             "      # a comment at the step's own indent\n"
             "        continue-on-error: true\n"
             "      # the next step's comment\n"
             "      - run: dotnet build\n")

    def test_a_key_after_a_comment_inside_the_step_is_read(self) -> None:
        self.assertEqual(
            "      - run: python3 gate.py\n        continue-on-error: true\n",
            step(self.BLOCK, "- run: python3 gate.py"))

    def test_the_step_ends_at_the_next_step_and_at_a_shallower_line(self) -> None:
        self.assertNotIn("dotnet build", step(self.BLOCK, "gate.py"))
        self.assertEqual("      - run: x\n", step("\n      - run: x\n    env:\n        A: 1\n", "run: x"))


class TheCiWiring(unittest.TestCase):
    # #547: a gate nothing runs reads exactly like one that passes.

    def gate_before_build(self, block: str, gate: str) -> None:
        self.assertIn(gate, block)
        self.assertIn("dotnet build", block)
        self.assertLess(block.index(gate), block.index("dotnet build"))

    def test_the_host_job_runs_the_gate_before_it_builds(self) -> None:
        # The head's copy: the proposal tested against its own tree, which a
        # pull request changing the gate needs; pin-gate.yml enforces.
        block = job("host")
        self.gate_before_build(block, "python3 .github/pin-gate/pin_gate.py")
        # The step whole, so a condition that never holds or a failure let through is a finding.
        self.assertEqual(
            "      - if: runner.os == 'Linux'\n        run: python3 .github/pin-gate/pin_gate.py\n",
            step(block, "run: python3 .github/pin-gate/pin_gate.py"))
        self.assertNotIn("continue-on-error", block)

    def test_the_commits_job_runs_the_gate_on_each_commit_before_building_it(self) -> None:
        # Each commit before the head is what a later bisect restores. The
        # loop runs the gate through `refusals` before building, and `held`
        # reads what it found against the fork point's refusals (#563).
        block = job("commits")
        # The base commit's copy, never the head's.
        self.assertIn(TAKE_FROM_BASE, block)
        self.assertIn("for judge in pin_gate.py judge_build.py; do", block)
        self.assertNotIn("cp .github/pin-gate/", block)
        helper = block[block.index("refusals() {"):block.index('for sha in "${shas[@]}"')]
        self.assertIn('python3 "$RUNNER_TEMP/$1" "${@:2}"', helper)
        self.assertIn('git merge-base "$BASE_SHA" "$HEAD_SHA"', helper)
        # At the fork point alone, a gate that does not run forgives nothing
        # rather than stopping the job; on a commit it still stops it, as a
        # failed `found=$(refusals ...)` does under `set -e`.
        self.assertIn("static=$(refusals pin_gate.py) ||", helper)
        self.assertIn("return 2", helper)
        # `found` stops nothing alone: the refusals a commit adds stop the build.
        self.assertIn('if [ -n "$added" ]; then printf \'%s\\n\' "$added"; exit 1; fi', helper)
        loop = block[block.index("for sha in"):]
        order = ["found=$(refusals pin_gate.py)", 'held "$found"', "\n            build\n"]
        for before, after in zip(order, order[1:]):
            self.assertLess(loop.index(before), loop.index(after))

    def test_the_commits_job_stops_on_a_range_git_cannot_read(self) -> None:
        # Read on a line of its own, the range stops the step under `set -e`
        # when git cannot resolve it, and the filter that forgives grep's empty
        # list never runs git.
        block = job("commits")
        read = 'range=$(git rev-list --reverse "$BASE_SHA..$HEAD_SHA")\n'
        self.assertIn(read, block)
        self.assertLess(block.index("set -euo pipefail"), block.index(read))
        mapped = next(line for line in block.splitlines() if "mapfile -t shas" in line)
        self.assertNotIn("git rev-list", mapped)
        self.assertLess(block.index(read), block.index(mapped))

    def read_range(self, *, before: str, forced: str) -> tuple[subprocess.CompletedProcess[str], list[str]]:
        """The commits step through its range read, in a repository of three commits, and those commits.

        It stops before `mapfile`, which macOS's bash 3.2 lacks; the step itself runs on Ubuntu alone.
        """
        bash = find_bash()
        self.assertIsNotNone(bash, "bash is required: the step under test is bash")
        whole = step(job("commits"), "name: Every commit before the head builds")
        self.assertIn("          FORCED: ${{ github.event.forced }}\n", whole)
        body = textwrap.dedent(whole.split("        run: |\n", 1)[1])
        read = 'range=$(git rev-list --reverse "$BASE_SHA..$HEAD_SHA")\n'
        body = body[:body.index(read) + len(read)] + 'echo "base=$BASE_SHA" "range="$range\n'
        with tempfile.TemporaryDirectory() as scratch:
            repo = Path(scratch) / "repo"
            repo.mkdir()
            (Path(scratch) / "gitconfig").write_bytes(b"")
            env = os.environ | {
                "GIT_CONFIG_GLOBAL": str(Path(scratch) / "gitconfig"),
                "GIT_CONFIG_NOSYSTEM": "1",
                "GIT_AUTHOR_NAME": "t",
                "GIT_AUTHOR_EMAIL": "t@t",
                "GIT_COMMITTER_NAME": "t",
                "GIT_COMMITTER_EMAIL": "t@t"}

            def git(*args: str) -> str:
                return subprocess.run(
                    ["git", *args],
                    cwd=repo,
                    env=env,
                    capture_output=True,
                    encoding="utf-8",
                    check=True).stdout.strip()

            git("init", "--quiet", "--initial-branch=main")
            for name in ("one", "two", "three"):
                git("commit", "--quiet", "--allow-empty", "-m", name)
            shas = git("rev-list", "--reverse", "HEAD").splitlines()
            (Path(scratch) / "step.sh").write_bytes(body.encode())
            done = subprocess.run(
                [bash, str(Path(scratch) / "step.sh")],
                cwd=repo,
                capture_output=True,
                encoding="utf-8",
                check=False,
                env=env | {"BASE_SHA": before or shas[0], "HEAD_SHA": shas[-1], "FORCED": forced})
        return done, shas

    def test_a_forced_push_whose_before_is_gone_reads_from_the_heads_parent(self) -> None:
        # A rewrite of main's history leaves the push's `before` in no branch, so no rerun finds it.
        done, shas = self.read_range(before="1" * 40, forced="true")
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)
        self.assertIn("::warning::", done.stdout)
        self.assertIn(f"base={shas[1]} range={shas[2]}\n", done.stdout)

    def test_a_base_that_is_gone_stops_any_other_event(self) -> None:
        # A pull request's payload has no `forced`, which reads as an empty string.
        for forced in ("false", ""):
            with self.subTest(forced=forced):
                done, _ = self.read_range(before="1" * 40, forced=forced)
                self.assertEqual(128, done.returncode, done.stdout + done.stderr)
                self.assertIn("Invalid revision range " + "1" * 40, done.stderr)
                self.assertEqual("", done.stdout)

    def test_a_base_the_checkout_holds_is_kept_whatever_the_push(self) -> None:
        for forced in ("true", "false", ""):
            with self.subTest(forced=forced):
                done, shas = self.read_range(before="", forced=forced)
                self.assertEqual(0, done.returncode, done.stdout + done.stderr)
                self.assertNotIn("::warning::", done.stdout)
                self.assertIn(f"base={shas[0]} range={shas[1]} {shas[2]}\n", done.stdout)

    def test_main_red_needs_every_other_job(self) -> None:
        # main-red reruns only as a dependent of the jobs a rerun replays, and
        # reads only the results it needs, so a job it does not need is one
        # whose red later attempt on main nobody reports.
        others, needs = main_red_needs((ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8"))
        self.assertTrue({"host", "commits", "smoke", "workflow-lint"} <= set(others), others)
        self.assertEqual(sorted(others), sorted(needs))

    def test_the_needs_reading_sees_a_job_left_out(self) -> None:
        text = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        cut = re.sub(r"(^  main-red:\n    needs: \[[^\]]*), workflow-lint\]", r"\1]", text, flags=re.MULTILINE)
        self.assertNotEqual(cut, text)
        others, needs = main_red_needs(cut)
        self.assertEqual(sorted(set(others) - set(needs)), ["workflow-lint"])

    def test_the_needs_reading_sees_a_job_id_with_digits_underscores_and_a_comment(self) -> None:
        text = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        added = text.replace("\n  main-red:\n", "\n  e2e_2:  # a job\n    runs-on: ubuntu-latest\n\n  main-red:\n", 1)
        self.assertNotEqual(added, text)
        others, needs = main_red_needs(added)
        self.assertEqual(sorted(set(others) - set(needs)), ["e2e_2"])


class TheWorkflowLintReach(unittest.TestCase):
    """`workflow-lint` is skipped only when its reach step saw a change that reaches no workflow."""

    def test_the_lint_runs_unless_the_reach_read_false(self) -> None:
        # A reach that failed sets no output, and an empty one lints; only cancelling the run stops it.
        block = job("workflow-lint")
        self.assertIn("    needs: workflow-lint-reach\n", block)
        self.assertIn("    if: ${{ !cancelled() && needs.workflow-lint-reach.outputs.lint != 'false' }}\n", block)
        self.assertIn("      lint: ${{ steps.reach.outputs.lint }}\n", job("workflow-lint-reach"))

    def decide(self, event: str, *, merge: bool = True, before: str | None = None, **changes: str) -> str:
        """The step's `lint` for a change of each path in `changes` ("add" or "move:<to>"), in a real repository."""
        bash = find_bash()
        self.assertIsNotNone(bash, "bash is required: the step under test is bash")
        whole = step(job("workflow-lint-reach"), "id: reach")
        self.assertIn(
            "        env:\n          EVENT: ${{ github.event_name }}\n"
            "          BEFORE: ${{ github.event.before }}\n",
            whole)
        body = textwrap.dedent(whole.split("        run: |\n", 1)[1])
        with tempfile.TemporaryDirectory() as scratch:
            repo = Path(scratch) / "repo"
            repo.mkdir()
            (Path(scratch) / "gitconfig").write_bytes(b"")
            env = os.environ | {
                "GIT_CONFIG_GLOBAL": str(Path(scratch) / "gitconfig"),
                "GIT_CONFIG_NOSYSTEM": "1",
                "GIT_AUTHOR_NAME": "t",
                "GIT_AUTHOR_EMAIL": "t@t",
                "GIT_COMMITTER_NAME": "t",
                "GIT_COMMITTER_EMAIL": "t@t"}

            def git(*args: str) -> str:
                return subprocess.run(
                    ["git", *args],
                    cwd=repo,
                    env=env,
                    capture_output=True,
                    encoding="utf-8",
                    check=True).stdout.strip()

            git("init", "--quiet", "--initial-branch=main")
            for path in [*changes, ".github/workflows/ci.yml"]:
                (repo / path).parent.mkdir(parents=True, exist_ok=True)
                (repo / path).write_text("base\n", encoding="utf-8")
            git("add", "-A")
            git("commit", "--quiet", "-m", "base")
            base = git("rev-parse", "HEAD")
            git("switch", "--quiet", "-c", "change")
            for path, how in changes.items():
                if how.startswith("move:"):
                    (repo / how[5:]).parent.mkdir(parents=True, exist_ok=True)
                    git("mv", path, how[5:])
                else:
                    (repo / path).write_text("changed\n", encoding="utf-8")
            git("add", "-A")
            git("commit", "--quiet", "--allow-empty", "-m", "change")
            if merge:
                git("switch", "--quiet", "main")
                git("merge", "--quiet", "--no-ff", "-m", "merge", "change")
            (Path(scratch) / "step.sh").write_bytes(body.encode())
            output = Path(scratch) / "output"
            done = subprocess.run(
                [bash, str(Path(scratch) / "step.sh")],
                cwd=repo,
                capture_output=True,
                encoding="utf-8",
                check=False,
                env=env | {"EVENT": event, "BEFORE": base if before is None else before, "GITHUB_OUTPUT": str(output)})
            self.assertEqual(0, done.returncode, done.stdout + done.stderr)
            lines = output.read_text(encoding="utf-8").splitlines()
        self.assertEqual(1, len(lines), lines)
        return lines[0]

    def test_a_pull_request_reaching_a_workflow_an_action_the_config_or_the_fixture_lints(self) -> None:
        for path in (
            ".github/workflows/ci.yml",
            ".github/workflows/new.yml",
            ".github/actions/setup/action.yml",
            ".github/actionlint.yaml",
            ".github/workflow-lint/broken-reference.yml"
        ):
            with self.subTest(path=path):
                self.assertEqual("lint=true", self.decide("pull_request", **{path: "add"}))

    def test_a_pull_request_reaching_none_of_them_skips(self) -> None:
        self.assertEqual(
            "lint=false",
            self.decide("pull_request", **{"src/Admin.Host/Program.cs": "add", ".github/pin-gate/pin_gate.py": "add"}))

    def test_a_workflow_moved_out_lints_by_the_side_it_left(self) -> None:
        self.assertEqual("lint=true", self.decide("pull_request", **{".github/workflows/old.yml": "move:docs/old.yml"}))

    def test_what_the_step_cannot_read_lints(self) -> None:
        # No merge commit to compare, an empty change, a `before` no fetch finds, an event it does not know.
        self.assertEqual("lint=true", self.decide("pull_request", merge=False, **{"src/a.cs": "add"}))
        self.assertEqual("lint=true", self.decide("pull_request"))
        self.assertEqual("lint=true", self.decide("push", before="0" * 40, **{"src/a.cs": "add"}))
        self.assertEqual("lint=true", self.decide("workflow_dispatch", **{"src/a.cs": "add"}))

    def test_a_push_reads_what_it_moved_main_by(self) -> None:
        self.assertEqual("lint=false", self.decide("push", **{"src/a.cs": "add"}))
        self.assertEqual("lint=true", self.decide("push", **{"src/a.cs": "add", ".github/workflows/x.yml": "add"}))


class TheEnforcingWorkflow(unittest.TestCase):
    """pin-gate.yml: the base commit's judges, from a workflow the pull request cannot alter."""

    TEXT = (ROOT / ".github/workflows/pin-gate.yml").read_text(encoding="utf-8")

    def test_it_runs_on_ci_starting_alone(self) -> None:
        # The default branch's copy of the workflow runs, never the head's; `pull_request_target`,
        # which also would, is blocked by GitHub's default policy on a public repository.
        on = self.TEXT[self.TEXT.index("\non:\n"):self.TEXT.index("\npermissions:")]
        self.assertEqual(["workflow_run"], re.findall(r"^  ([a-z_]+):", on, re.MULTILINE))
        self.assertIn("    workflows: [ci]\n    types: [requested]\n", on)
        # The run it hears is ci.yml's, by that workflow's name.
        ci = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        self.assertTrue(ci.startswith("name: ci\n"))

    def test_every_job_holds_a_pull_requests_run_alone(self) -> None:
        self.assertIn("    if: github.event.workflow_run.event == 'pull_request'\n", job("pin-gate", "pin-gate.yml"))
        # No status is written for a fork's head, a commit a branch here may also hold.
        self.assertIn(
            "    if: >-\n      github.event.workflow_run.event == 'pull_request' &&\n"
            "      github.event.workflow_run.head_repository.full_name == github.repository\n",
            job("pending", "pin-gate.yml"))
        # The verdict waits on `pending`, so it is skipped wherever `pending` was.
        self.assertIn(
            "    needs: [pending, pin-gate]\n    if: always() && needs.pending.result == 'success'\n",
            job("report", "pin-gate.yml"))

    def test_its_token_writes_statuses_alone_and_only_where_nothing_of_the_head_runs(self) -> None:
        self.assertIn("\npermissions: {}\n", self.TEXT)
        self.assertIn(
            "    permissions:\n      contents: read\n      packages: read\n    steps:",
            job("pin-gate", "pin-gate.yml"))
        self.assertEqual(["statuses", "statuses"], re.findall(r"(\w+):\s*write\b", self.TEXT))
        for name in ("pending", "report"):
            block = job(name, "pin-gate.yml")
            with self.subTest(job=name):
                self.assertIn("      statuses: write\n", block)
                for text in ("actions/checkout@", "dotnet", "python", "contents:", "packages:"):
                    self.assertNotIn(text, block)

    def test_the_verdicts_are_the_checks_962_requires_posted_on_the_head(self) -> None:
        for name in ("pending", "report"):
            block = job(name, "pin-gate.yml")
            with self.subTest(job=name):
                self.assertIn("for os in ubuntu-latest windows-latest; do", block)
                self.assertIn('-f context="pin-gate ($os)"', block)
                self.assertIn('"repos/$REPO/statuses/$HEAD_SHA"', block)
                self.assertIn("HEAD_SHA: ${{ github.event.workflow_run.head_sha }}", block)
        # The legs carry another name, since their own check runs land on the default branch's commit.
        self.assertIn("    name: judge (${{ matrix.os }})\n", job("pin-gate", "pin-gate.yml"))
        report = job("report", "pin-gate.yml")
        self.assertIn('-v name="judge ($os)"', report)
        # Only a leg that passed passes; a cancelled, skipped or missing one is an error.
        self.assertIn("success) state=success;", report)
        self.assertIn("failure) state=failure;", report)
        self.assertIn("*) state=error;", report)

    # The jobs API's answers come from files, one a read, the last repeated; a post and a sleep are written down.
    STUBS = r"""
gh() {
  case "$*" in
    *"/jobs?"*)
      echo read >> reads
      n=$(wc -l < reads | tr -d ' ')
      while [ ! -f "answer-$n" ]; do n=$((n - 1)); done
      cat "answer-$n" ;;
    *"/statuses/"*)
      for arg in "$@"; do
        case "$arg" in state=*|context=*|description=*) printf '%s\n' "$arg" >> posted ;; esac
      done ;;
    *) echo "unexpected: gh $*" >&2; return 1 ;;
  esac
}
sleep() { echo "$1" >> slept; }
"""
    PASSED = ["state=success", "description=the default branch's judges passed the head"]

    def verdicts(self, *reads: dict[str, str]) -> tuple[dict[str, list[str]], list[int]]:
        """What the report step posts for each context, and its sleeps, when the jobs API answers `reads` in turn.

        A read maps a leg's operating system to its conclusion. The step's own shell runs, `gh` and `sleep` aside.
        """
        bash = find_bash()
        self.assertIsNotNone(bash, "bash is required: the step under test is bash")
        body = step(job("report", "pin-gate.yml"), "Post each leg's verdict").split("        run: |\n", 1)[1]
        with tempfile.TemporaryDirectory() as scratch:
            where = Path(scratch)
            (where / "step.sh").write_bytes((self.STUBS + textwrap.dedent(body)).encode())
            for n, read in enumerate(reads, 1):
                # The report job is listed beside the legs, and has no conclusion while it runs.
                rows = [
                    ("pending", "success"),
                    *((f"judge ({leg})", end) for leg, end in read.items()),
                    ("report", "none")]
                (where / f"answer-{n}").write_bytes("".join(f"{name}\t{end}\n" for name, end in rows).encode())
            env = os.environ | {"REPO": "o/r", "HEAD_SHA": "0" * 40, "RUN_ID": "1", "RUN_ATTEMPT": "1", "RUN_URL": "u"}
            done = subprocess.run(
                [bash, "step.sh"],
                cwd=where,
                env=env,
                capture_output=True,
                encoding="utf-8",
                check=False)
            self.assertEqual(0, done.returncode, done.stderr)
            lines = (where / "posted").read_text(encoding="utf-8").splitlines()
            slept = where / "slept"
            sleeps = [int(line) for line in slept.read_text(encoding="utf-8").split()] if slept.exists() else []
        posts = [lines[at:at + 3] for at in range(0, len(lines), 3)]
        self.assertEqual(
            ["context=pin-gate (ubuntu-latest)", "context=pin-gate (windows-latest)"],
            [context for _, context, _ in posts])
        return {context.removeprefix("context="): [state, text] for state, context, text in posts}, sleeps

    def test_a_leg_whose_conclusion_is_not_recorded_yet_is_read_again(self) -> None:
        # `needs:` says every leg has ended, but the jobs API can still hold no conclusion for one.
        late = {"ubuntu-latest": "success", "windows-latest": "none"}
        posted, sleeps = self.verdicts(late, late, {"ubuntu-latest": "success", "windows-latest": "success"})
        self.assertEqual({"pin-gate (ubuntu-latest)": self.PASSED, "pin-gate (windows-latest)": self.PASSED}, posted)
        self.assertEqual(2, len(sleeps))

    def test_a_leg_whose_conclusion_never_comes_is_an_error_inside_the_jobs_timeout(self) -> None:
        posted, sleeps = self.verdicts({"ubuntu-latest": "success", "windows-latest": "none"})
        self.assertEqual(
            {
                "pin-gate (ubuntu-latest)": self.PASSED,
                "pin-gate (windows-latest)": ["state=error", "description=the leg did not finish: none"]},
            posted)
        timeout = re.search(r"^    timeout-minutes: (\d+)$", job("report", "pin-gate.yml"), re.MULTILINE)
        self.assertIsNotNone(timeout)
        self.assertGreater(sum(sleeps), 0)
        self.assertLess(sum(sleeps), int(timeout.group(1)) * 60 / 2)

    def test_a_recorded_conclusion_is_posted_at_the_first_read(self) -> None:
        posted, sleeps = self.verdicts({"ubuntu-latest": "failure", "windows-latest": "cancelled"})
        self.assertEqual(
            {
                "pin-gate (ubuntu-latest)": [
                    "state=failure",
                    "description=a judge refused the head, or its build failed"],
                "pin-gate (windows-latest)": ["state=error", "description=the leg did not finish: cancelled"]},
            posted)
        self.assertEqual([], sleeps)

    def test_a_leg_the_run_does_not_list_is_an_error_at_the_first_read(self) -> None:
        posted, sleeps = self.verdicts({"ubuntu-latest": "success"})
        self.assertEqual(
            ["state=error", "description=the leg did not finish: no such job"],
            posted["pin-gate (windows-latest)"])
        self.assertEqual([], sleeps)

    def test_a_fork_is_refused_before_anything_is_checked_out(self) -> None:
        refusal = self.TEXT.index('if [ "$HEAD_REPO" != "$REPO" ]; then')
        self.assertLess(refusal, self.TEXT.index("actions/checkout@"))
        self.assertIn("HEAD_REPO: ${{ github.event.workflow_run.head_repository.full_name }}", self.TEXT)

    def test_the_head_is_checked_out_with_no_token(self) -> None:
        checkout = step(self.TEXT, "actions/checkout@")
        self.assertIn("ref: ${{ github.event.workflow_run.head_sha }}", checkout)
        self.assertIn("persist-credentials: false", checkout)
        self.assertIn("fetch-depth: 0", checkout)

    def test_both_judges_come_from_the_base_commit_and_never_the_head(self) -> None:
        take = step(self.TEXT, "Take both judges from the base commit")
        # Under `workflow_run`, `github.sha` is the default branch's commit this workflow was taken from.
        self.assertIn("BASE_SHA: ${{ github.sha }}", take)
        self.assertIn("for judge in pin_gate.py judge_build.py; do", take)
        self.assertIn(TAKE_FROM_BASE, take)
        self.assertIn('if [ ! -s "$out/$judge" ]; then', take)
        self.assertNotIn("cp ", self.TEXT)
        self.assertNotIn("python .github/pin-gate/", self.TEXT)
        self.assertNotIn("python3 .github/pin-gate/", self.TEXT)

    def test_the_static_judge_runs_before_the_head_builds_and_each_log_before_the_next(self) -> None:
        judge = 'run: python -I "$RUNNER_TEMP/pin-gate/judge_build.py" '
        order = [
            "Take both judges from the base commit",
            'run: python -I "$RUNNER_TEMP/pin-gate/pin_gate.py"\n',
            "- run: dotnet build -bl:${{ runner.temp }}/debug.binlog",
            judge + '"$RUNNER_TEMP/debug.binlog"\n',
            "- run: dotnet build --configuration Release -bl:${{ runner.temp }}/release.binlog",
            judge + '"$RUNNER_TEMP/release.binlog"\n']
        at = 0
        for text in order:
            self.assertIn(text, self.TEXT[at:], text)
            at = self.TEXT.index(text, at) + len(text)
        self.assertNotIn("dotnet build", self.TEXT[:self.TEXT.index(order[1])])

    def test_no_judge_step_is_conditional_or_forgiven(self) -> None:
        for text in ("pin-gate/pin_gate.py", '"$RUNNER_TEMP/debug.binlog"', '"$RUNNER_TEMP/release.binlog"'):
            whole = step(self.TEXT, text)
            for key in ("if:", "continue-on-error"):
                with self.subTest(step=text, key=key):
                    self.assertNotIn(key, whole)
        self.assertNotIn("continue-on-error", self.TEXT)
        self.assertNotIn("actions/cache", self.TEXT)

    def test_a_run_of_a_head_in_main_s_cache_scope_can_save_nothing_there(self) -> None:
        # `ci.yml` restores the harness legs' proofs from that scope, and a job's own key overrides the workflow's.
        for name in ("pin-gate.yml", "main-red-guard.yml"):
            text = (ROOT / ".github/workflows" / name).read_text(encoding="utf-8")
            with self.subTest(workflow=name):
                self.assertEqual(["cache-mode: read"], re.findall(r"^[ \t]*cache-mode:.*$", text, re.MULTILINE))

    def test_no_workflow_keeps_a_cache_but_the_harness_legs_proofs(self) -> None:
        kept = {
            "ci.yml": ["actions/cache/restore", "actions/cache/save"],
            "main-red-guard.yml": ["actions/cache/restore"]}
        for path in sorted((ROOT / ".github/workflows").glob("*.yml")):
            text = path.read_text(encoding="utf-8")
            with self.subTest(workflow=path.name):
                self.assertEqual(kept.get(path.name, []), re.findall(r"actions/cache[\w/-]*", text))
                self.assertIsNone(re.search(r"^\s+cache(-dependency-path)?:", text, re.MULTILINE))
                # setup-node caches unasked once a package.json names npm.
                self.assertEqual(text.count("actions/setup-node@"), text.count("package-manager-cache: false"))

    def test_the_cache_reading_sees_a_cache(self) -> None:
        text = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        self.assertGreater(text.count("actions/setup-node@"), 0)
        added = text.replace("package-manager-cache: false", "cache: npm", 1)
        self.assertIsNotNone(re.search(r"^\s+cache(-dependency-path)?:", added, re.MULTILINE))
        self.assertNotEqual(added.count("actions/setup-node@"), added.count("package-manager-cache: false"))

    def test_it_judges_on_both_operating_systems(self) -> None:
        # A condition can key an import on the operating system, as in the host job.
        self.assertIn("os: [ubuntu-latest, windows-latest]", self.TEXT)
        self.assertIn("runs-on: ${{ matrix.os }}", self.TEXT)


def main_red_needs(text: str) -> tuple[list[str], list[str]]:
    """ci.yml's jobs other than main-red, and the jobs main-red needs."""
    jobs = re.findall(r"^  ([A-Za-z0-9_-]+):[ \t]*(?:#.*)?$", text[text.index("\njobs:\n"):], re.MULTILINE)
    needs = re.search(r"^  main-red:\n    needs: \[([^\]]*)\]", text, re.MULTILINE)
    assert needs, "ci.yml's main-red job names no needs list"
    return [name for name in jobs if name != "main-red"], [n.strip() for n in needs.group(1).split(",")]


if __name__ == "__main__":
    unittest.main()
