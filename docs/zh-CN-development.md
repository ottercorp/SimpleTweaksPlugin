# 简体中文与新功能开发

调研基线为 `227f8bd`，使用国服 Dalamud 15.0.4.2 编译。以下统计针对仓库和 Release DLL。玩家本地缓存、Crowdin 最新译文和游戏内可见的功能可能不同。

## 为什么选了中文还会看到英文

1. [SetupLocalization](../SimpleTweaksPlugin.cs) 只在配置的 `Language` 为空值时按客户端语言选择默认值。简体中文对应 `zh-CN`。已有配置优先。
2. [Loc.LoadLanguage](../Loc.cs) 先读 `GetPluginLocDirectory()/zh-CN/strings.json`，文件不存在才查程序集资源 `SimpleTweaksPlugin.Localization.zh-CN.json`。本地文件和资源不会逐条合并。若只创建了语言根目录，写缓存前还需要创建 `zh-CN` 子目录。
3. [项目文件](../SimpleTweaksPlugin.csproj) 未把 [中文 JSON](../Localization/zh-CN.json) 声明为嵌入资源。实测 Release DLL 资源列表为空，插件 ZIP 也没有语言文件。新安装没有缓存时，单改仓库 JSON 不会改变显示。
4. [设置页](../SimpleTweaksPluginConfig.cs) 的 `Update Translations` 从 Crowdin 更新语言列表和当前语言文件，按住 Shift 可强制更新。该按钮没有传重载回调。下载完成后重新选择 `zh-CN`，或重载插件。手工改缓存前先备份，在线更新会覆盖它。
5. `Loc.Localize` 按完整键取 `message`。缺键时返回调用方的默认文本并记入内存。根目录 [strings.json](../strings.json) 是对照材料，运行时不会读它。直接写进 ImGui 的文案如 `Language & Localization` 不走词典，需要先改为调用本地化函数。

### 缺口有多大

| 分析范围 | 键数 | 中文文件有对应键 | 缺键 |
| --- | ---: | ---: | ---: |
| 根目录英文快照 | 642 | 435 | 207 |
| Release 功能名 | 181 | 123 | 58 |
| Release 功能说明 | 181 | 122 | 59 |

第一行按两个 JSON 的顶层键做差集，缺少 62 个名称、55 个说明、90 个其他键。后两行按编译产物中具体的 `BaseTweak` 子类读取 `Key`、名称与说明特性，排除管理器和 `IDisabledTweak`，保留受运行条件限制的功能。两种口径有重叠，不能相加。当前 12 个名称和说明键在英文快照中也不存在。键存在不保证翻译准确。

**两个可复现的例子**

- [跨界传送菜单](../Tweaks/UiAdjustment/ImprovedWorldVisit.cs) 现在直接继承 `Tweak`，键为 `ImprovedWorldVisit / Name` 和 `ImprovedWorldVisit / Description`。两个 JSON 仍用 `UiAdjustments@ImprovedWorldVisit` 前缀。导入中文词典后，旧键能返回中文，新键回退到英文。应迁移词条，避免为修翻译改动功能 ID。
- [自动锁定操作栏](../Tweaks/AutoLockHotbar.cs) 的名称、说明已有中文，四个自动配置项都缺中文，例如 `AutoLockHotbar / Lock Cross Hotbar`。补名称和说明仍会留下英文选项。

**建议处理顺序**　先确保离线安装能读到中文资源，并明确旧缓存与内置词条如何合并。再迁移旧键、补齐名称和说明，最后逐页检查配置、提示和硬编码文案。Debug 版可在语言选项选 `DEBUG` 显示 `#键名#`。切回英文后逐页展开设置，再点 `Export Localizable` 导出到剪贴板。导出会主动访问功能名和说明，其他动态文案只有触发过才会进入词典。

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

用 .NET 10 和国服 Dalamud API 15，在仓库根目录运行以下命令。此云环境先执行 `export PATH="/workspace/.simpletweaks/bin:$PATH"`。

```sh
dotnet restore SimpleTweaksPlugin.sln --locked-mode
dotnet build SimpleTweaksPlugin.sln -c Debug --no-restore
dotnet build SimpleTweaksPlugin.sln -c Release --no-restore
```

在游戏中用 `/tweaks` 搜索中英文名称，检查启用、停用、再次启用和重载。对上面的示例，启用后 `/sthello` 应只在本地打印一次，停用后应解除注册。另用无语言缓存和已有旧缓存的配置分别检查中文显示。
