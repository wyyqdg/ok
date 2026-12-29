import pathlib
import sys
import tarfile

root = pathlib.Path("BiliBiliToolPro")
additions = {
    "src/Ray.BiliBiliTool.Web/Components/Layout/NavMenu.razor": (
        '<MudNavGroup Title="贴吧" Icon="@Icons.Material.Filled.Forum">\n'
        '    <MudNavLink Href="Tieba">贴吧签到</MudNavLink>\n'
        '    <MudNavLink Href="Configurations/TiebaTaskConfig">签到配置</MudNavLink>\n'
        '</MudNavGroup>\n\n', ""
    ),
    "src/Ray.BiliBiliTool.Web/Program.cs": (
        "    builder.Services.AddTiebaServices(builder.Configuration);\n\n", ""
    ),
    "src/Ray.BiliBiliTool.Web/Extensions/ServiceCollectionQuartzConfiguratorExtensions.cs": (
        '        AddBiliJob<TiebaJob>(quartz, TiebaJob.Key, "TiebaTaskConfig:Cron", configuration);\n\n', ""
    ),
    "src/Ray.BiliBiliTool.Web/Services/SchedulerConfigurationStartup.cs": (
        '            [TiebaJob.Key] = "TiebaTaskConfig",\n', ""
    ),
    "src/Ray.BiliBiliTool.Web/appsettings.json": (
        '  },\n  "TiebaTaskConfig": {\n    "IsEnable": false,\n    "Cron": "0 30 7 * * ?"\n  },\n  "TiebaCookies": []\n}',
        '  }\n}'
    ),
}


def normalized(content):
    try:
        return content.decode("utf-8-sig").replace("\r\n", "\n").rstrip("\n") + "\n"
    except UnicodeDecodeError:
        return content


def is_tieba_addition(path):
    prefixes = (
        "src/Ray.BiliBiliTool.Agent/Tieba/",
        "src/Ray.BiliBiliTool.Agent/GitHub/",
        "src/Ray.BiliBiliTool.Application.Contracts/Tieba/",
        "src/Ray.BiliBiliTool.DomainService/Dtos/Tieba/",
        "src/Ray.BiliBiliTool.Web/Components/Pages/Tieba/",
        "src/Ray.BiliBiliTool.Web/Services/Pages/Tieba/",
    )
    exact = {
        "src/Ray.BiliBiliTool.Application.Contracts/ITiebaTaskAppService.cs",
        "src/Ray.BiliBiliTool.Application/TiebaTaskAppService.cs",
        "src/Ray.BiliBiliTool.Config/Options/TiebaTaskOptions.cs",
        "src/Ray.BiliBiliTool.DomainService/Interfaces/ITiebaDomainService.cs",
        "src/Ray.BiliBiliTool.DomainService/Interfaces/ITiebaUpstreamDomainService.cs",
        "src/Ray.BiliBiliTool.DomainService/TiebaDomainService.cs",
        "src/Ray.BiliBiliTool.DomainService/TiebaUpstreamDomainService.cs",
        "src/Ray.BiliBiliTool.Web/Components/Comps/AccountActions.razor",
        "src/Ray.BiliBiliTool.Web/Components/Comps/AccountCookieDialog.razor",
        "src/Ray.BiliBiliTool.Web/Components/Pages/Configs/TiebaTaskConfig.razor",
        "src/Ray.BiliBiliTool.Web/Components/Pages/Configs/TiebaTaskConfig.razor.cs",
        "src/Ray.BiliBiliTool.Web/Controllers/TiebaController.cs",
        "src/Ray.BiliBiliTool.Web/Extensions/TiebaServiceExtensions.cs",
        "src/Ray.BiliBiliTool.Web/Jobs/TiebaJob.cs",
        "test/Ray.BiliBiliTool.Agent.UnitTests/TiebaClientExtensionsTests.cs",
        "test/Ray.BiliBiliTool.Agent.UnitTests/TiebaApiTests.cs",
        "test/Ray.BiliBiliTool.Agent.UnitTests/TiebaQrLoginTests.cs",
        "test/Ray.BiliBiliTool.DomainService.UnitTests/TiebaDomainServiceTests.cs",
        "test/Ray.BiliBiliTool.Application.UnitTests/TiebaTaskAppServiceTests.cs",
        "test/Ray.BiliBiliTool.Web.ComponentTests/TiebaPageTests.cs",
        "test/Ray.BiliBiliTool.Web.ComponentTests/TiebaQrLoginDialogTests.cs",
        "test/Ray.BiliBiliTool.Web.ComponentTests/TiebaSettingsTests.cs",
        "test/Ray.BiliBiliTool.Web.ComponentTests/TiebaRunStateTests.cs",
        "test/Ray.BiliBiliTool.Web.ComponentTests/TiebaRunReportTests.cs",
        "test/Ray.BiliBiliTool.Host.IntegrationTests/TiebaExecutionTests.cs",
    }
    return path in exact or path.startswith(prefixes)


failures = []
upstream_paths = set()
with tarfile.open(sys.argv[1], "r:gz") as archive:
    for member in archive.getmembers():
        if not member.isfile():
            continue
        path = member.name.partition("/")[2]
        if not path.startswith(("src/", "test/")):
            continue
        upstream_paths.add(path)
        current = root / path
        if not current.is_file():
            failures.append("Missing upstream file: " + path)
            continue
        actual = normalized(current.read_bytes())
        if path in additions:
            addition, replacement = additions[path]
            if actual.count(addition) != 1:
                failures.append("Unexpected Tieba integration: " + path)
                continue
            actual = actual.replace(addition, replacement, 1)
        expected = normalized(archive.extractfile(member).read())
        if actual != expected:
            failures.append("Modified BiliTool upstream file: " + path)

for directory in (root / "src", root / "test"):
    for current in directory.rglob("*"):
        if not current.is_file():
            continue
        relative = current.relative_to(root).as_posix()
        if any(part in {"bin", "obj"} for part in current.relative_to(root).parts):
            continue
        if relative not in upstream_paths and not is_tieba_addition(relative):
            failures.append("Unexpected custom file: " + relative)

if failures:
    raise SystemExit("\n".join(failures))
print(f"Verified {len(upstream_paths)} upstream files; only five explicit Tieba integration additions allowed.")
