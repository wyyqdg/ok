import hashlib
import json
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


compatibility_patches = {
    "src/Ray.BiliBiliTool.Agent/BiliBiliAgent/Dtos/ApiApi/VipBigPoint/TaskInfo.cs": [
        [
            "    public required SingTaskItem Sing_task_item { get; set; }\n",
            "    public SingTaskItem? Sing_task_item { get; set; }\n"
        ],
        [
            "    public int state { get; set; }\n",
            "    public int state { get; set; } = -1;\n"
        ],
        [
            "    public int complete_times { get; set; }\n",
            "    public int complete_times { get; set; } = -1;\n"
        ]
    ],
    "src/Ray.BiliBiliTool.DomainService/VipBigPointDomainService.cs": [
        [
            "        if (allTasks.Code != 0 || allTasks.Data is null)\n            throw new BiliBusinessException(allTasks.ToJsonStr());\n",
            "        if (allTasks.Code != 0 || allTasks.Data is null)\n            throw new BiliBusinessException(allTasks.ToJsonStr());\n        if (allTasks.Data.Task_info?.Modules is null || allTasks.Data.point_info is null)\n            throw new BiliBusinessException(\"大会员积分任务总览缺少有效数据，不能确认完成\");\n"
        ],
        [
            "        var re = await completeFunc(taskCode, ck);\n\n        //确认\n        if (re)\n        {\n            var combine = await GetCombineAsync(ck);\n            module = combine.Task_info.Modules.FirstOrDefault(x => x.module_title == moduleCode);\n            bonusTask = module?.common_task_item.FirstOrDefault(x => x.task_code == taskCode);\n            var success = bonusTask is { state: 3, complete_times: >= 1 };\n            logger.LogInformation(\"确认：{re}\", success ? \"成功，经验 +10\" : \"失败\");\n        }\n",
            "        var completed = await completeFunc(taskCode, ck);\n        if (!completed)\n            throw new BiliBusinessException($\"大会员积分子项 {taskCode} 的完成接口未返回成功，不能确认完成\");\n        var combine = await GetCombineAsync(ck);\n        module = combine.Task_info.Modules.FirstOrDefault(item => item.module_title == moduleCode);\n        bonusTask = module?.common_task_item.FirstOrDefault(item => item.task_code == taskCode);\n        if (bonusTask is not { state: 3, complete_times: >= 1 })\n            throw new BiliBusinessException($\"大会员积分子项 {taskCode} 未获得服务端完成确认，请稍后重试\");\n        logger.LogInformation(\"确认：成功（服务端任务状态已完成；具体到账以积分明细为准）\");\n"
        ]
    ]
}


def normalized(content):
    try:
        return content.decode("utf-8-sig").replace("\r\n", "\n").rstrip("\n") + "\n"
    except UnicodeDecodeError:
        return content


def is_allowed_addition(path):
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
        "test/Ray.BiliBiliTool.Agent.UnitTests/VipBigPointCompatibilityTests.cs",
        "test/Ray.BiliBiliTool.DomainService.UnitTests/VipBigPointCompletionTests.cs",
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


manifest = json.loads(pathlib.Path(".github/upstream-enhancements.json").read_text(encoding="utf-8"))
if manifest.get("upstream_revision") != "b7fa477e547f82fd29ef5671da6ec74ffec3df65":
    raise SystemExit("Unexpected enhancement upstream revision")
if manifest.get("reference_revision") != "2f89308eced07b16d0739bf2dc6a2652d11dffa2":
    raise SystemExit("Unexpected enhancement reference revision")
enhancements = manifest["files"]
for relative, entry in enhancements.items():
    if not relative.startswith(("src/", "test/")) or ".." in pathlib.PurePosixPath(relative).parts:
        raise SystemExit("Invalid enhancement manifest path")
    if entry.get("kind") not in {"modified", "addition"} or not entry.get("reason"):
        raise SystemExit("Missing enhancement change description: " + relative)


def digest(content):
    return hashlib.sha256(content.encode("utf-8") if isinstance(content, str) else content).hexdigest()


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
        expected = normalized(archive.extractfile(member).read())
        if path in enhancements:
            if path in additions and actual.count(additions[path][0]) != 1:
                failures.append("Missing or duplicated Tieba integration: " + path)
            entry = enhancements[path]
            if entry["kind"] != "modified" or digest(expected) != entry.get("upstream_sha256"):
                failures.append("Enhancement upstream base mismatch: " + path)
            if digest(actual) != entry.get("integrated_sha256"):
                failures.append("Unreviewed enhancement modification: " + path)
            continue
        if path in additions:
            addition, replacement = additions[path]
            if actual.count(addition) != 1:
                failures.append("Unexpected Tieba integration: " + path)
                continue
            actual = actual.replace(addition, replacement, 1)
        for original, patched in compatibility_patches.get(path, []):
            if actual.count(patched) != 1:
                failures.append("Unexpected compatibility patch: " + path)
                break
            actual = actual.replace(patched, original, 1)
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
        if relative in enhancements:
            entry = enhancements[relative]
            if digest(normalized(current.read_bytes())) != entry.get("integrated_sha256"):
                failures.append("Enhancement source/test hash mismatch: " + relative)
            if relative not in upstream_paths and entry["kind"] != "addition":
                failures.append("Enhancement expected an upstream file: " + relative)
        elif relative not in upstream_paths and not is_allowed_addition(relative):
            failures.append("Unexpected custom file: " + relative)

for relative in enhancements:
    if not (root / relative).is_file():
        failures.append("Missing declared enhancement file: " + relative)

if failures:
    raise SystemExit("\n".join(failures))
print(f"Verified {len(upstream_paths)} upstream files; five explicit Tieba integrations, {len(compatibility_patches)} exact VIP compatibility files and {len(enhancements)} individually hash-pinned enhancement files checked.")
