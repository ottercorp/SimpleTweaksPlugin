# 简体中文与新功能开发

## 中文词典的加载与更新

[SetupLocalization](../SimpleTweaksPlugin.cs) 优先使用已保存的语言设置。未设置时，简体中文客户端默认选择 `zh-CN`。即使无法连接 Crowdin，设置页也会列出简体中文。

- 启动或切换语言时，[TranslationFiles](../Localization/TranslationFiles.cs) 先加载 DLL 内置的 [zh-CN.json](../Localization/zh-CN.json)，再用 `GetPluginLocDirectory()/zh-CN/strings.json` 里的有效译文按键覆盖。缺键、空译文和损坏的缓存不会让内置译文失效。
- 选择简体中文或点击 `Update Translations` 时，插件从 [S3](https://s3.ffxiv.wang/xlassets/pluginfiles/SimpleTweaks.zip) 获取中文包，只读取 `zh-CN/strings.json`。验证通过后才替换缓存并刷新当前界面。下载失败时继续使用本地词典。更新成功后一小时内可按住 Shift 强制刷新。
- 其他可下载语言仍使用 Crowdin。点击更新按钮也会按需刷新 Crowdin 的语言列表，中文包的安装不依赖这份列表。
- [Loc.Localize](../Loc.cs) 按完整键查找译文，找不到时使用调用方提供的默认文本。根目录的 [strings.json](../strings.json) 仅供对照。直接写在 ImGui 中的文案需要接入本地化函数才能翻译。

## 发布简体中文

编辑 `Localization/zh-CN.json` 并提交 PR。[发布工作流](../.github/workflows/publish-zh-cn.yml) 会校验词典，生成仅含 `zh-CN/strings.json` 的 `SimpleTweaks.zip`。PR 只生成 GitHub Actions 产物。词典变更合入 `main` 后自动上传，也可以在 Actions 中选择 `Publish Simplified Chinese translations`，对 `main` 执行 `Run workflow` 补发当前版本。

在插件仓库或对该仓库可用的组织 Actions 配置中设置以下参数。其他仓库的单独配置不会自动共享。

| 名称 | 位置 | 用途 |
| --- | --- | --- |
| `AWS_S3_ENDPOINT` | Variables | S3 API 的 HTTPS 地址，不含桶名与对象路径 |
| `AWS_ACCESS_KEY_ID` | Secrets 或 Variables | 上传账号的访问密钥 ID，优先使用 Secret |
| `AWS_SECRET_ACCESS_KEY` | Secrets | 对应的访问密钥 |
| `AWS_REGION` | Variables，可选 | 签名区域，默认 `us-east-1` |

工作流仅对 `s3://xlassets/pluginfiles/SimpleTweaks.zip` 调用一次 `PutObject`，沿用国服公开读取权限。上传账号只需对该对象授予 `s3:PutObject` 和 `s3:PutObjectAcl`。注意 [XLAssets 的全量同步](https://github.com/ottercorp/XLAssets/blob/master/.github/workflows/S3.yml) 仍包含同名旧包，后续同步前应排除此对象，避免覆盖新译文。

## 历史缺口

以下统计和两个例子保留自 `227f8bd` 的初次调研，使用国服 Dalamud 15.0.4.2 编译。后续提交已补充词条。

| 分析范围 | 键数 | 中文文件有对应键 | 缺键 |
| --- | ---: | ---: | ---: |
| 根目录英文快照 | 642 | 435 | 207 |
| Release 功能名 | 181 | 123 | 58 |
| Release 功能说明 | 181 | 122 | 59 |

第一行按两个 JSON 的顶层键做差集，缺少 62 个名称、55 个说明、90 个其他键。后两行按编译产物中具体的 `BaseTweak` 子类读取 `Key`、名称与说明特性，排除管理器和 `IDisabledTweak`，保留受运行条件限制的功能。两种口径有重叠，不能相加。当时有 12 个名称和说明键在英文快照中也不存在。键存在不保证翻译准确。

**当时的两个例子**

- [跨界传送菜单](../Tweaks/UiAdjustment/ImprovedWorldVisit.cs) 直接继承 `Tweak`，键为 `ImprovedWorldVisit / Name` 和 `ImprovedWorldVisit / Description`。当时两个 JSON 仍用 `UiAdjustments@ImprovedWorldVisit` 前缀。导入中文词典后，旧键能返回中文，新键回退到英文。应迁移词条，避免为修翻译改动功能 ID。
- [自动锁定操作栏](../Tweaks/AutoLockHotbar.cs) 的名称、说明已有中文，四个自动配置项都缺中文，例如 `AutoLockHotbar / Lock Cross Hotbar`。补名称和说明仍会留下英文选项。

**查找缺键**　Debug 版可在语言选项选 `DEBUG` 显示 `#键名#`。切回英文后逐页展开设置，再点 `Export Localizable` 导出到剪贴板。导出会主动访问功能名和说明，其他动态文案只有触发过才会进入词典。

## 新增一个功能

[插件入口](../SimpleTweaksPlugin.cs) 将当前程序集交给 [TweakProvider](../TweakSystem/TweakProvider.cs)，自动发现非抽象的 `Tweak` 子类并通过无参构造实例化。无需手工注册或修改 `Tweaks.md` 才能加载。目录不决定功能 ID。

| 需求 | 基类或入口 | 仓库示例 |
| --- | --- | --- |
| 独立开关、事件响应 | `Tweak` | [AutoLockHotbar](../Tweaks/AutoLockHotbar.cs) |
| 聊天栏命令 | `CommandTweak` | [PidCommand](../Tweaks/PidCommand.cs) |
| 接入已有分组 | `UiAdjustments.SubTweak`、`ChatTweaks.SubTweak`、`TooltipTweaks.SubTweak` | [PrintSearchComment](../Tweaks/Chat/PrintSearchComment.cs) |

例如，在 `Tweaks/HelloCommand.cs` 添加以下类即可实现本地问候命令。此处仅演示开发方式，当前插件未添加该命令。

```csharp
using SimpleTweaksPlugin.Tweaks.AbstractTweaks;
using SimpleTweaksPlugin.TweakSystem;

namespace SimpleTweaksPlugin.Tweaks;

[TweakName("Greeting Command")]
[TweakDescription("Prints a greeting in your chat window.")]
public sealed class HelloCommand : CommandTweak {
    protected override string Command => "/sthello";
    protected override string HelpMessage => LocString("Help", "Print a greeting.");
    protected override void OnCommand(string args) {
        Service.Chat.Print(LocString("Greeting", "Hello!"));
    }
}
```

[CommandTweak](../Tweaks/AbstractTweaks/CommandTweak.cs) 在启用时注册命令，停用时移除。中文词典需提供 `HelloCommand / Name`、`HelloCommand / Description`、`HelloCommand / Help` 和 `HelloCommand / Greeting`。例如以下条目可合并到中文 JSON 的顶层对象。

```json
{
  "HelloCommand / Name": { "message": "问候命令", "description": "Tweak Name" },
  "HelloCommand / Description": { "message": "在自己的聊天窗口显示一句问候。", "description": "Tweak Description" },
  "HelloCommand / Help": { "message": "显示问候语。", "description": "Command help" },
  "HelloCommand / Greeting": { "message": "你好！", "description": "Greeting text" }
}
```

### 有配置或事件时

- [BaseTweak](../TweakSystem/BaseTweak.cs) 默认用类名作键，`[TweakKey]` 可指定稳定 ID。分组子功能通常带 `管理器名@类名` 前缀。改名或迁移基类时要检查旧开关、配置和译文键。
- 使用 `[TweakAutoConfig]` 时，提供可写的配置属性，类型继承 `TweakConfig`。在公开字段上用 `[TweakConfigOption("English label", localizeKey: "StableKey")]`，对应 `功能键 / StableKey`。省略 `localizeKey` 时使用标签原文。
- 默认自动配置在 `Enable()` 之前加载，停用时保存。框架管理带事件特性的方法，例如 `[TerritoryChanged]`。手动订阅的事件需在 `Disable()` 中退订，并恢复改动过的界面状态。

### 验证

用 .NET 10、Python 3 和国服 Dalamud API 15，在仓库根目录运行以下命令。将 `DALAMUD_HOME` 指向 Dalamud DLL 所在目录。此云环境先执行 `export PATH="/workspace/.simpletweaks/bin:$PATH"`。

```sh
dotnet restore SimpleTweaksPlugin.sln --locked-mode
dotnet build SimpleTweaksPlugin.sln -c Debug --no-restore
dotnet build SimpleTweaksPlugin.sln -c Release --no-restore
python3 .github/scripts/package-zh-cn.py bin/SimpleTweaks.zip
dotnet run --file .github/scripts/check-translations.cs -- Release bin/SimpleTweaks.zip
```

在游戏中用 `/tweaks` 搜索中英文名称，检查启用、停用、再次启用和重载。对上面的示例，启用后 `/sthello` 应只在本地打印一次，停用后应解除注册。另用无语言缓存和已有旧缓存的配置分别检查中文显示。
