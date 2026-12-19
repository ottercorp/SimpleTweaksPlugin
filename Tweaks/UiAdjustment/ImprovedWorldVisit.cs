using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.Classes;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;
using KamiToolKit.Premade.Node;
using KamiToolKit.Premade.Node.Simple;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using SimpleTweaksPlugin.Events;
using SimpleTweaksPlugin.TweakSystem;
using SimpleTweaksPlugin.Utility;

namespace SimpleTweaksPlugin.Tweaks.UiAdjustment;

[TweakName("Cleaner World Visit Menu")]
[TweakDescription("Choose a four-column overview or the native region selector for World Visit on Chinese servers.")]
[TweakTags("跨界传送", "大区", "World Visit", "7.58")]
[TweakAutoConfig(saveOnChange: true)]
public unsafe class ImprovedWorldVisit : Tweak {
    // The Chinese client now assigns all of these worlds to one DC in the World sheet.
    // Keep the SDO server-status ordering and use the mascots shown by DcTraveler.
    private static readonly (string Name, uint MascotIcon, uint[] Worlds)[] ChineseDataCenters = [
        ("陆行鸟", 234006, [1042, 1044, 1081, 1060, 1167, 1173, 1174, 1175]),
        ("莫古力", 234001, [1170, 1171, 1172, 1076, 1113, 1121, 1166, 1176]),
        ("猫小胖", 234002, [1043, 1169, 1106, 1045, 1177, 1178, 1179]),
        ("豆豆柴", 234022, [1192, 1183, 1180, 1186, 1201]),
    ];

    private static readonly int ChineseWorldCount = ChineseDataCenters.Sum(dc => dc.Worlds.Length);
    private const short ListX = 23;
    private const short ListY = 68;
    private const short ListHeaderY = 44;

    public enum VisitLayout { Columns, Native }

    public sealed class Configs : TweakConfig {
        public VisitLayout Layout { get; set; } = VisitLayout.Columns;
    }

    public Configs Config { get; private set; } = new();

    private nint setupAddon;
    private VisitLayout activeLayout;
    private bool bypass;
    private GridWindowState? gridWindow;
    private ChineseWorldLayout? chineseLayout;
    private NativeWorldList? nativeList;
    private Dictionary<string, int>? regionByWorld;
    private static readonly string[] RegionNames = ChineseDataCenters.Select(dc => dc.Name).ToArray();

    private void DrawConfig(ref bool changed) {
        var cn = PluginConfig.Language == "zh-CN";
        DrawLayout(VisitLayout.Columns, LocString("Columns", cn ? "四列总览（含“手气不错”）" : "Four columns with random destination"), ref changed);
        DrawLayout(VisitLayout.Native, LocString("Native", cn ? "原生大区下拉框（按 7.58 旧大区筛选）" : "Native dropdown by region (7.58)"), ref changed);
    }

    private void DrawLayout(VisitLayout layout, string label, ref bool changed) {
        if (ImGui.RadioButton($"{label}##{Key}{layout}", Config.Layout == layout) && Config.Layout != layout) {
            Config.Layout = layout;
            changed = true;
        }

        if (!ImGui.IsItemHovered()) return;
        var path = Path.Join(PluginInterface.AssemblyLocation.DirectoryName, "TweakPreviews", $"{Key}.{layout}.png");
        if (!File.Exists(path)) return;
        var image = Service.TextureProvider.GetFromFile(path).GetWrapOrDefault();
        if (image == null) return;
        var scale = Math.Min(1f, 600f / Math.Max(image.Width, image.Height));
        ImGui.BeginTooltip();
        ImGui.Image(image.Handle, new Vector2(image.Width, image.Height) * scale);
        ImGui.EndTooltip();
    }

    [AddonPostSetup("WorldTravelSelect")]
    [AddonPostRequestedUpdate("WorldTravelSelect")]
    [AddonPostRefresh("WorldTravelSelect")]
    private void SetupWorldTravelSelect(AtkUnitBase* unitBase) {
        if (setupAddon != 0 && setupAddon != (nint)unitBase) return;
        if (setupAddon == 0 || activeLayout != Config.Layout) {
            ClearLayouts();
            setupAddon = (nint)unitBase;
            activeLayout = Config.Layout;
            bypass = Service.KeyState[VirtualKey.SHIFT];
        }
        if (bypass) return;
        if (activeLayout == VisitLayout.Native) {
            // A refresh can rebuild the tree without recreating the addon.
            if (nativeList != null && !nativeList.TryRefresh()) {
                nativeList.Dispose();
                nativeList = null;
            }
            return;
        }
        SimpleLog.Log("Rebuild World Visit Menu");

        var headerNode = unitBase->GetTextNodeById(19);
        var list = unitBase->GetComponentListById(20);

        if (headerNode == null || list == null || list->OwnerNode == null) return;

        gridWindow ??= new GridWindowState(unitBase);
        for (uint i = 2; i <= 22; i++) {
            if (i == headerNode->NodeId || i == list->OwnerNode->NodeId) continue;
            var n = unitBase->GetNodeById(i);
            if (n != null) n->ToggleVisibility(false);
        }

        headerNode->SetPositionShort(16, ListHeaderY);
        list->OwnerNode->SetPositionShort(ListX, ListY);

        var player = Service.Objects.LocalPlayer;
        var currentWorld = player?.CurrentWorld.RowId ?? 0;
        if (GetRegionIndex(currentWorld) >= 0 && list->GetComponentType() == ComponentType.TreeList) {
            chineseLayout ??= new ChineseWorldLayout(unitBase, headerNode, list);
            try {
                if (chineseLayout.TryApply(currentWorld, player?.HomeWorld.RowId ?? 0)) return;
            } catch {
                ClearChineseLayout();
                throw;
            }
        }

        ClearChineseLayout();
        SetSingleColumnSize(unitBase, list);
    }

    [AddonPreDraw("WorldTravelSelect")]
    private void DrawWorldTravelSelect(AtkUnitBase* addon) {
        if (!addon->IsVisible) return;
        if (setupAddon == 0 || activeLayout != Config.Layout) SetupWorldTravelSelect(addon);
        if (setupAddon != (nint)addon || bypass || activeLayout != VisitLayout.Native) return;

        // The game may not have populated its tree yet on PostSetup.
        if (nativeList == null) {
            var currentWorld = Service.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;
            var region = GetRegionIndex(currentWorld);
            if (region < 0) return;
            regionByWorld ??= ReadHistoricalRegions();
            if (regionByWorld == null) return;
            nativeList = NativeWorldList.TryOpen(addon, regionByWorld, RegionNames, region, Service.AddonEvents);
        }
        nativeList?.PrepareDraw();
    }

    private static Dictionary<string, int>? ReadHistoricalRegions() {
        var sheet = Service.Data.GetExcelSheet<World>();
        var result = new Dictionary<string, int>(ChineseWorldCount, StringComparer.Ordinal);
        for (var index = 0; index < ChineseDataCenters.Length; index++) {
            foreach (var id in ChineseDataCenters[index].Worlds) {
                if (!sheet.TryGetRow(id, out var world)) return null;
                var name = world.Name.ExtractText();
                if (name.Length == 0 || !result.TryAdd(name, index)) return null;
            }
        }
        return result;
    }

    [AddonFinalize("WorldTravelSelect")]
    private void FinalizeWorldTravelSelect(AtkUnitBase* addon) {
        if (setupAddon == (nint)addon) ClearLayouts();
    }

    protected override void Disable() {
        if (setupAddon != 0) Service.Framework.RunOnFrameworkThread(ClearLayouts).GetAwaiter().GetResult();
    }

    private void ClearLayouts() {
        nativeList?.Dispose();
        nativeList = null;
        ClearChineseLayout();
        gridWindow?.Restore();
        gridWindow = null;
        setupAddon = 0;
    }

    // The native selector reuses nodes that the compact layout hides or moves.
    private sealed class GridWindowState {
        private readonly AtkUnitBase* addon;
        private readonly ushort width, height;
        private readonly List<(uint Id, bool Visible, float X, float Y)> nodes = [];

        public GridWindowState(AtkUnitBase* addon) {
            this.addon = addon;
            ushort w, h;
            addon->GetSize(&w, &h, false);
            width = w;
            height = h;
            for (uint id = 2; id <= 22; id++) {
                var node = addon->GetNodeById(id);
                if (node != null) nodes.Add((id, node->IsVisible(), node->X, node->Y));
            }
        }

        public void Restore() {
            if (width >= 14 && height > 0) UiHelper.SetWindowSize(addon, width, height);
            foreach (var (id, visible, x, y) in nodes) {
                var node = addon->GetNodeById(id);
                if (node == null) continue;
                if (id is 19 or 20) node->SetPositionFloat(x, y);
                node->ToggleVisibility(visible);
            }
            addon->UpdateCollisionNodeList(false);
        }
    }

    private static int GetRegionIndex(uint worldId) {
        for (var index = 0; index < ChineseDataCenters.Length; index++) {
            if (ChineseDataCenters[index].Worlds.Contains(worldId)) return index;
        }
        return -1;
    }

    // Mode 1 has an extra leading world name. Status entries start one slot after names.
    internal static int GetWorldNamesStart(AtkUnitBase* addon) {
        if (addon->AtkValues == null) return -1;
        var values = addon->AtkValuesSpan;
        if (values.Length <= 8 || values[8].Type != AtkValueType.UInt || values[8].UInt > 1) return -1;
        return 2 + (int)values[8].UInt;
    }

    private void ClearChineseLayout() {
        var layout = chineseLayout;
        chineseLayout = null;
        layout?.Dispose();
    }

    private static void SetSingleColumnSize(AtkUnitBase* addon, AtkComponentList* list) =>
        UiHelper.SetWindowSize(addon, (ushort)(ListX * 2 + list->OwnerNode->GetWidth()),
            (ushort)(ListY + ListX + list->OwnerNode->GetHeight()));

    private sealed class ChineseWorldLayout(AtkUnitBase* addon, AtkTextNode* listHeader, AtkComponentList* list) : IDisposable {
        private const int ColumnWidth = 140;
        private const int ColumnGap = 8;
        private const int HeadingHeight = 28;
        private const int DividerHeight = 4;
        private const int GridY = ListHeaderY + HeadingHeight + 8;
        private const int RowHeight = 24;
        private const int MascotSize = 120;
        private const int RandomButtonWidth = 112;
        private const int RandomButtonHeight = 28;
        private static readonly int GridWidth = ChineseDataCenters.Length * (ColumnWidth + ColumnGap) - ColumnGap;
        private static readonly int GridHeight = ChineseDataCenters.Max(dc => dc.Worlds.Length) * RowHeight;
        private static readonly int FooterDividerY = GridY + GridHeight + 4;
        private static readonly int RandomButtonY = FooterDividerY + DividerHeight + 8;
        private readonly bool originalHeaderVisibility = listHeader->IsVisible();
        private readonly bool originalListVisibility = list->OwnerNode->IsVisible();
        private readonly List<(NodeBase Node, Vector2 Position)> nodes = [];
        private readonly Dictionary<string, SelectableTextNode> options = new(StringComparer.Ordinal);
        private TextButtonNode? randomButton;
        private bool windowResized;

        public bool TryApply(uint currentWorld, uint homeWorld) {
            if (!TryReadDestinations(out var choices)) return false;

            windowResized = true;
            UiHelper.SetWindowSize(addon, (ushort)(ListX * 2 + GridWidth), (ushort)(RandomButtonY + RandomButtonHeight + ListX));

            if (options.Count == 0 && !BuildColumns(currentWorld, homeWorld)) return false;
            if (choices.Keys.Any(name => !options.ContainsKey(name))) return false;

            if (randomButton == null) {
                AttachNode(new HorizontalLineNode {
                    Position = new Vector2(ListX + 8, FooterDividerY),
                    Size = new Vector2(GridWidth - 16, DividerHeight),
                    Alpha = 0.65f,
                    IsVisible = true,
                });
                randomButton = new TextButtonNode {
                    String = "手气不错",
                    Position = new Vector2(ListX + (GridWidth - RandomButtonWidth) / 2f, RandomButtonY),
                    Size = new Vector2(RandomButtonWidth, RandomButtonHeight),
                    IsVisible = true,
                    OnClick = SelectRandomWorld,
                };
                AttachNode(randomButton);
            }
            randomButton.IsEnabled = choices.Values.Any(choice => choice.CanVisit);

            // The native window resize scales the attached coordinates when its size changes.
            foreach (var (node, position) in nodes) node.Position = position;

            foreach (var (name, option) in options) {
                var canVisit = choices.TryGetValue(name, out var choice) && choice.CanVisit;
                option.EnableHighlight = canVisit;
                option.CollisionNode.ShowClickableCursor = canVisit;
                option.TextNode.Alpha = canVisit ? 1f : 0.55f;
                if (!canVisit) option.IsHovered = false;
            }

            listHeader->ToggleVisibility(false);
            list->OwnerNode->ToggleVisibility(false);
            addon->UpdateCollisionNodeList(false);
            return true;
        }

        private bool TryReadDestinations(out Dictionary<string, (int CallbackIndex, bool CanVisit)> choices) {
            choices = new Dictionary<string, (int, bool)>(StringComparer.Ordinal);
            var tree = (AtkComponentTreeList*)list;
            var count = tree->Items.Count;
            if (count <= 1 || count > ChineseWorldCount + 1) return false;
            var header = tree->GetItem(0);
            if (header == null || !header->Type.HasFlag(TreeListItemType.SectionHeader)) return false;

            var firstWorldString = GetWorldNamesStart(addon);
            if (firstWorldString < 0) return false;
            var stage = AtkStage.Instance();
            if (stage == null) return false;
            var names = stage->GetStringArrayData(StringArrayType.WorldTranslate);
            var status = stage->GetNumberArrayData(NumberArrayType.WorldTranslate);
            if (names == null || names->StringArray == null || status == null || status->IntArray == null) return false;

            // The tree's renderers are shared by multiple rows. The item ordinal
            // points to the original destination in the live WorldTranslate arrays.
            for (var index = 1; index < count; index++) {
                var item = tree->GetItem(index);
                if (item == null || item->Type.HasFlag(TreeListItemType.SectionHeader) || item->UIntValues.Count < 3) return false;
                var ordinal = item->UIntValues[2];
                if (ordinal >= count - 1) return false;
                var nameIndex = firstWorldString + (int)ordinal;
                var statusIndex = nameIndex + 1;
                if (nameIndex >= names->Size || statusIndex >= status->Size) return false;

                var name = new ReadOnlySeStringSpan(names->StringArray[nameIndex].AsSpan()).ExtractText();
                var canVisit = (status->IntArray[statusIndex] & 5) == 1;
                if (name.Length == 0 || !choices.TryAdd(name, (index + 1, canVisit))) return false;
            }

            return true;
        }

        private bool BuildColumns(uint currentWorld, uint homeWorld) {
            var worldSheet = Service.Data.GetExcelSheet<World>();
            for (var column = 0; column < ChineseDataCenters.Length; column++) {
                var (heading, mascotIcon, worlds) = ChineseDataCenters[column];
                var x = ListX + column * (ColumnWidth + ColumnGap);
                AttachNode(new IconImageNode {
                    IconId = mascotIcon,
                    Position = new Vector2(x + (ColumnWidth - MascotSize) / 2f, GridY + GridHeight - MascotSize),
                    Size = new Vector2(MascotSize),
                    FitTexture = true,
                    Alpha = 0.08f,
                    IsVisible = true,
                });
                AttachNode(new TextNode {
                    String = heading,
                    Position = new Vector2(x, ListHeaderY),
                    Size = new Vector2(ColumnWidth, HeadingHeight),
                    AlignmentType = AlignmentType.Center,
                    FontSize = 16,
                    TextColor = ColorHelper.GetColor(2),
                    IsVisible = true,
                });
                AttachNode(new HorizontalLineNode {
                    Position = new Vector2(x + 8, ListHeaderY + HeadingHeight),
                    Size = new Vector2(ColumnWidth - 16, DividerHeight),
                    IsVisible = true,
                });

                for (var row = 0; row < worlds.Length; row++) {
                    if (!worldSheet.TryGetRow(worlds[row], out var world)) return false;
                    var name = world.Name.ExtractText();
                    var option = new SelectableTextNode {
                        String = name,
                        Position = new Vector2(x, GridY + row * RowHeight),
                        Size = new Vector2(ColumnWidth, RowHeight),
                        EnableSelection = false,
                        IsVisible = true,
                    };
                    option.TextNode.Position = Vector2.Zero;
                    option.TextNode.AlignmentType = AlignmentType.Center;
                    option.TextNode.FontSize = 13;
                    if (world.RowId == currentWorld || world.RowId == homeWorld) {
                        AddWorldMarker(option, world.RowId == currentWorld);
                    }
                    option.CollisionNode.AddEvent(AtkEventType.MouseClick, () => SelectWorld(name));
                    AttachNode(option);
                    options.Add(name, option);
                }
            }

            return true;
        }

        private static void AddWorldMarker(SelectableTextNode option, bool isCurrentWorld) {
            const float iconSize = 18f;
            const float iconGap = 3f;
            const float atlasPartSize = 24f;
            ushort textWidth, textHeight;
            option.TextNode.Node->GetTextDrawSize(&textWidth, &textHeight);
            var textLeft = (ColumnWidth - textWidth) / 2f;

            // These are the home and destination sprites from WorldTravelSelect's native atlas.
            var marker = new SimpleImageNode {
                TextureCoordinates = new Vector2(isCurrentWorld ? 120 : 72, 0),
                TextureSize = new Vector2(atlasPartSize),
                Size = new Vector2(atlasPartSize),
                Scale = new Vector2(iconSize / atlasPartSize),
                Position = new Vector2(textLeft - iconSize - iconGap, (RowHeight - iconSize) / 2f),
                WrapMode = WrapMode.Tile,
                TexturePath = "ui/uld/WorldTransrate.tex",
                IsVisible = true,
            };
            marker.AttachNode(option);
        }

        private void SelectWorld(string name) {
            if (!addon->IsVisible || !TryReadDestinations(out var choices) ||
                !choices.TryGetValue(name, out var choice) || !choice.CanVisit) return;

            OpenWorldVisitConfirmation(choice.CallbackIndex);
        }

        private void SelectRandomWorld() {
            if (!addon->IsVisible || !TryReadDestinations(out var choices)) return;

            var available = choices.Where(entry => entry.Value.CanVisit && options.ContainsKey(entry.Key)).ToArray();
            if (available.Length == 0) return;
            var choice = available[Random.Shared.Next(available.Length)].Value;
            OpenWorldVisitConfirmation(choice.CallbackIndex);
        }

        private void OpenWorldVisitConfirmation(int callbackIndex) {
            // The tree's ListItemClick sends [0, itemIndex + 1] to the World Travel agent.
            var values = stackalloc AtkValue[2] {
                new() { Type = AtkValueType.Int, Int = 0 },
                new() { Type = AtkValueType.Int, Int = callbackIndex },
            };
            addon->FireCallback(2, values);
        }

        private void AttachNode(NodeBase node) {
            nodes.Add((node, node.Position));
            node.AttachNode(addon->RootNode);
        }

        public void Dispose() {
            foreach (var (node, _) in nodes) node.Dispose();
            if (windowResized) {
                listHeader->ToggleVisibility(originalHeaderVisibility);
                list->OwnerNode->ToggleVisibility(originalListVisibility);
            }
        }
    }
}
