using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Addon.Events.EventDataTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Common.Math;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using Lumina.Text.ReadOnly;

namespace SimpleTweaksPlugin.Tweaks.UiAdjustment;

internal sealed unsafe class NativeWorldList : IDisposable
{
    private const int SelectableWorldState = 1;
    private const int SelectableHomeWorldState = 3;
    private const uint WorldMarkerNodeId = 3;

    private readonly int worldNamesStart;
    private readonly int treeItemCount;
    private readonly bool originalTreeVisibility;
    private readonly bool originalFilteredVisibility;
    private readonly AtkUnitBase* addon;
    private readonly AtkResNode* panel;
    private readonly AtkComponentDropDownList* selector;
    private readonly AtkComponentTreeList* worldTree;
    private readonly AtkComponentList* filteredList;
    private readonly AtkComponentButton* previousButton;
    private readonly AtkComponentButton* nextButton;
    private readonly bool previousEnabled;
    private readonly bool nextEnabled;
    private readonly IAddonEventManager events;
    private readonly List<NativeEvent> nativeEvents = new();
    private readonly List<IAddonEventHandle> eventHandles = new();
    private readonly NativeLabels regionLabels;
    private readonly Region[] regions;
    private int selectedRegion;
    private bool disposed;
    private bool showingMarkerTooltip;

    private readonly record struct WorldRow(int Index, nint Address, uint Ordinal, string Name);
    private readonly record struct NativeEvent(nint Node, AtkEventType Type, uint Param, nint NodeParam, bool Global);
    private readonly record struct Region(WorldRow[] Worlds, NativeLabels Labels);

    private WorldRow[] VisibleWorlds => regions[selectedRegion].Worlds;

    private NativeWorldList(AtkUnitBase* addon, AtkResNode* panel, AtkComponentDropDownList* selector,
        AtkComponentTreeList* worldTree, AtkComponentList* filteredList, AtkComponentButton* previousButton,
        AtkComponentButton* nextButton, List<WorldRow>[] worlds,
        string[] labels, int worldNamesStart, IAddonEventManager events)
    {
        this.worldNamesStart = worldNamesStart;
        treeItemCount = worldTree->Items.Count;
        originalTreeVisibility = worldTree->OwnerNode->IsVisible();
        originalFilteredVisibility = filteredList->OwnerNode->IsVisible();
        this.addon = addon;
        this.panel = panel;
        this.selector = selector;
        this.worldTree = worldTree;
        this.filteredList = filteredList;
        this.previousButton = previousButton;
        this.nextButton = nextButton;
        this.events = events;
        previousEnabled = previousButton->IsEnabled;
        nextEnabled = nextButton->IsEnabled;
        regionLabels = new NativeLabels(labels);
        regions = worlds.Select(rows => new Region(rows.ToArray(),
            new NativeLabels(rows.Select(world => world.Name).ToArray()))).ToArray();
    }

    public static NativeWorldList? TryOpen(AtkUnitBase* addon, Dictionary<string, int> historicalRegions,
        string[] labels, int currentRegion, IAddonEventManager events)
    {
        if (!addon->IsReady || (uint)currentRegion >= labels.Length) return null;
        var worldNamesStart = ImprovedWorldVisit.GetWorldNamesStart(addon);
        if (worldNamesStart < 0) return null;
        var panel = addon->GetNodeById(2);
        var selector = (AtkComponentDropDownList*)FindComponent(addon, 4, ComponentType.DropDownList);
        var previous = (AtkComponentButton*)FindComponent(addon, 5, ComponentType.Button);
        var next = (AtkComponentButton*)FindComponent(addon, 6, ComponentType.Button);
        var filtered = (AtkComponentList*)FindComponent(addon, 7, ComponentType.List);
        var tree = (AtkComponentTreeList*)FindComponent(addon, 20, ComponentType.TreeList);
        if (panel == null || panel->IsVisible() || previous == null || next == null ||
            filtered == null || filtered->ListLength != 0 || selector == null ||
            selector->List == null || selector->List->ListLength != 0 ||
            tree == null || tree->Items.Count is < 2 or > 128)
            return null;

        var stage = AtkStage.Instance();
        if (stage == null)
            return null;
        var names = stage->GetStringArrayData(StringArrayType.WorldTranslate);
        if (names == null || names->StringArray == null || names->Size <= worldNamesStart)
            return null;

        var worlds = labels.Select(_ => new List<WorldRow>()).ToArray();
        for (int index = 0; index < tree->Items.Count; index++)
        {
            var item = tree->GetItem(index);
            if (item == null)
                return null;
            if ((item->Type & (TreeListItemType.Group | TreeListItemType.SectionHeader)) != 0)
                continue;
            if (item->IsHidden || item->UIntValues.Count != 3)
                return null;
            uint ordinal = item->UIntValues[2];
            if (ordinal >= names->Size - worldNamesStart)
                return null;
            string name = ReadWorldName(names, worldNamesStart + (int)ordinal);
            if (!historicalRegions.TryGetValue(name, out int region) || (uint)region >= worlds.Length)
                return null;
            worlds[region].Add(new WorldRow(index, (nint)item, ordinal, name));
        }

        if (worlds.All(rows => rows.Count == 0)) return null;
        var instance = new NativeWorldList(addon, panel, selector, tree, filtered, previous, next, worlds, labels, worldNamesStart, events);
        try
        {
            instance.Attach(currentRegion);
            return instance;
        }
        catch
        {
            instance.Dispose();
            throw;
        }
    }

    private void Attach(int initialRegion)
    {
        DetachEvent(&selector->OwnerNode->AtkResNode, AtkEventType.ListItemHighlight);
        var listNode = &filteredList->OwnerNode->AtkResNode;
        BindEvent(listNode, AtkEventType.ListItemClick, OnWorldClick);
        BindEvent(listNode, AtkEventType.ListItemRollOver, OnWorldRollOver);
        BindEvent(listNode, AtkEventType.ListItemRollOut, (_, _) => HideMarkerTooltip());
        BindEvent(&previousButton->OwnerNode->AtkResNode, AtkEventType.ButtonClick, (_, e) => StepRegion(e, -1));
        BindEvent(&nextButton->OwnerNode->AtkResNode, AtkEventType.ButtonClick, (_, e) => StepRegion(e, 1));

        regionLabels.Apply(selector->List);
        selector->SelectItem(initialRegion);
        ShowRegion(initialRegion);
    }

    private static string ReadWorldName(StringArrayData* names, int index) =>
        new ReadOnlySeStringSpan(names->StringArray[index].AsSpan()).ExtractText();

    public bool TryRefresh()
    {
        if (treeItemCount != worldTree->Items.Count || ImprovedWorldVisit.GetWorldNamesStart(addon) != worldNamesStart ||
            selector->List->ListLength != regions.Length || filteredList->ListLength != VisibleWorlds.Length)
            return false;
        var stage = AtkStage.Instance();
        if (stage == null) return false;
        var names = stage->GetStringArrayData(StringArrayType.WorldTranslate);
        if (names == null || names->StringArray == null) return false;
        foreach (var region in regions)
        {
            foreach (var row in region.Worlds)
            {
                if (FindOriginal(row) == null || row.Ordinal >= names->Size - worldNamesStart ||
                    ReadWorldName(names, worldNamesStart + (int)row.Ordinal) != row.Name)
                    return false;
            }
        }
        UpdateDisabledRows();
        return true;
    }

    public void PrepareDraw()
    {
        if (selector->IsOpen)
        {
            HideMarkerTooltip();
            regionLabels.PaintMenu(selector->List);
        }
        else
        {
            int index = selector->GetSelectedItemIndex();
            if (index != selectedRegion && (uint)index < regions.Length)
                ShowRegion(index);
        }

        // The addon can restore its flat layout during its own update.
        SetVisible(panel, true);
        SetVisible(&worldTree->OwnerNode->AtkResNode, false);
        SetVisible(&filteredList->OwnerNode->AtkResNode, true);
        RepaintWorldRows();
    }

    private void RepaintWorldRows()
    {
        var rows = VisibleWorlds;
        for (int index = 0; index < rows.Length; index++)
        {
            var renderer = filteredList->GetItemRenderer(index);
            if (renderer == null || renderer->ListItemIndex != index || renderer->ButtonTextNode == null ||
                renderer->ButtonTextNode->NodeText.ToString() == rows[index].Name)
                continue;

            var populator = renderer->Populator;
            if (populator.EventListener == (AtkEventListener*)addon && populator.PopulateWithRenderer != null &&
                renderer->RowTemplateNodeCountByte == 4 && renderer->RowTemplateNodeList != null)
                populator.PopulateWithRenderer(populator.EventListener, (int)rows[index].Ordinal,
                    renderer->RowTemplateNodeList, renderer);
        }
    }

    private void ShowRegion(int index)
    {
        HideMarkerTooltip();
        selectedRegion = index;
        var region = regions[index];
        region.Labels.Apply(filteredList);
        UpdateDisabledRows();
        if (region.Worlds.Length > 0) filteredList->ScrollToItem(0);
        filteredList->UpdateListItems();
        previousButton->SetEnabledState(index > 0);
        nextButton->SetEnabledState(index + 1 < regions.Length);
    }

    private void UpdateDisabledRows()
    {
        var rows = VisibleWorlds;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            filteredList->SetItemDisabledState(i,
                FindOriginal(row) == null || worldTree->GetItemDisabledState(row.Index));
        }
    }

    private void StepRegion(AddonEventData e, int direction)
    {
        int index = selectedRegion + direction;
        if (!CanHandleInput(e) || (uint)index >= regions.Length)
            return;
        selector->SelectItem(index);
        ShowRegion(index);
    }

    private AtkComponentTreeListItem* FindOriginal(WorldRow world)
    {
        if (world.Index >= worldTree->Items.Count)
            return null;
        var item = worldTree->GetItem(world.Index);
        return item != null && (nint)item == world.Address && !item->IsHidden && item->UIntValues.Count == 3 && item->UIntValues[2] == world.Ordinal
            ? item : null;
    }

    private AtkComponentTreeListItem* FindAvailableWorld(WorldRow world)
    {
        var item = FindOriginal(world);
        if (item == null || worldTree->GetItemDisabledState(world.Index) || (item->State & TreeListItemState.Disabled) != 0)
            return null;
        var stage = AtkStage.Instance();
        if (stage == null)
            return null;
        var names = stage->GetStringArrayData(StringArrayType.WorldTranslate);
        var states = stage->GetNumberArrayData(NumberArrayType.WorldTranslate);
        return names != null && states != null && names->StringArray != null && states->IntArray != null &&
            ImprovedWorldVisit.GetWorldNamesStart(addon) == worldNamesStart &&
            world.Ordinal < names->Size - worldNamesStart && world.Ordinal < states->Size - worldNamesStart - 1 &&
            ReadWorldName(names, worldNamesStart + (int)world.Ordinal) == world.Name &&
            states->IntArray[worldNamesStart + 1 + (int)world.Ordinal] is SelectableWorldState or SelectableHomeWorldState
            ? item : null;
    }

    private void OnWorldClick(AddonEventType eventType, AddonEventData e)
    {
        int index = GetEventRow(e);
        if (index < 0)
            return;

        var world = VisibleWorlds[index];
        var item = FindAvailableWorld(world);
        var registered = FindAddonEvent(&worldTree->OwnerNode->AtkResNode, AtkEventType.ListItemClick);
        if (item == null || registered == null)
            return;

        // The native tree event carries both the visible row index and its item.
        var data = *(AtkEventData*)e.AtkEventDataPointer;
        data.ListItemData.ListItem = item;
        data.ListItemData.ListItemRenderer = worldTree->GetItemRenderer(world.Index);
        data.ListItemData.SelectedIndex = world.Index;

        var click = *registered;
        if ((click.State.StateFlags & AtkEventStateFlags.IsGlobalEvent) != 0)
            click.Listener->ReceiveGlobalEvent(AtkEventType.ListItemClick, (int)click.Param, &click, &data);
        else
            click.Listener->ReceiveEvent(AtkEventType.ListItemClick, (int)click.Param, &click, &data);
    }

    private void OnWorldRollOver(AddonEventType eventType, AddonEventData e)
    {
        HideMarkerTooltip();
        int index = GetEventRow(e);
        if (index < 0)
            return;

        var stage = AtkStage.Instance();
        if (stage == null)
            return;

        var world = VisibleWorlds[index].Name;
        int tooltipIndex;
        if (world == ReadAddonText(3).ToString())
            tooltipIndex = 5;
        else if (world == ReadAddonText(4).ToString())
            tooltipIndex = 6;
        else
            return;

        var label = ReadAddonText(tooltipIndex);
        var renderer = filteredList->GetItemRenderer(index);
        if (label.Value == null || renderer == null || renderer->ListItemIndex != index)
            return;
        var icon = renderer->UldManager.SearchNodeById(WorldMarkerNodeId);
        if (icon == null || icon->Type != NodeType.Image || !icon->IsVisible())
            return;

        var args = stackalloc AtkTooltipManager.AtkTooltipArgs[1];
        args->Ctor();
        args->TextArgs.Text = label;
        stage->TooltipManager.ShowTooltip(AtkTooltipType.Text, addon->Id, &renderer->OwnerNode->AtkResNode,
            args, &PositionMarkerTooltip);
        showingMarkerTooltip = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void PositionMarkerTooltip(float* x, float* y, AtkResNode* row)
    {
        Bounds bounds;
        row->GetBounds(&bounds);
        // The game centers the tooltip at x and places it above y.
        *x = bounds.Pos2.X - bounds.Width / 4f;
        *y = bounds.Pos2.Y - bounds.Height / 5f;
    }

    private CStringPointer ReadAddonText(int index)
    {
        if (addon->AtkValues == null || index >= addon->AtkValuesCount)
            return default;
        var value = addon->AtkValues[index];
        return value.Type is AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString
            ? value.String : default;
    }

    private void HideMarkerTooltip()
    {
        if (!showingMarkerTooltip)
            return;
        showingMarkerTooltip = false;
        var stage = AtkStage.Instance();
        if (stage != null)
            stage->TooltipManager.HideTooltip(addon->Id);
    }

    private bool CanHandleInput(AddonEventData e) =>
        !disposed && !selector->IsOpen && addon->IsVisible && e.AddonPointer == (nint)addon;

    private int GetEventRow(AddonEventData e)
    {
        if (!CanHandleInput(e) || e.AtkEventDataPointer == 0)
            return -1;
        int index = ((AtkEventData*)e.AtkEventDataPointer)->ListItemData.SelectedIndex;
        return (uint)index < VisibleWorlds.Length ? index : -1;
    }

    private void BindEvent(AtkResNode* node, AtkEventType type, IAddonEventManager.AddonEventDelegate handler)
    {
        DetachEvent(node, type);
        eventHandles.Add(events.AddEvent((nint)addon, (nint)node, (AddonEventType)type, handler)
            ?? throw new InvalidOperationException($"Unable to bind {type} on native node {node->NodeId}."));
    }

    private void DetachEvent(AtkResNode* node, AtkEventType type)
    {
        var e = FindAddonEvent(node, type);
        if (e == null)
            return;
        bool global = (e->State.StateFlags & AtkEventStateFlags.IsGlobalEvent) != 0;
        nativeEvents.Add(new NativeEvent((nint)node, type, e->Param, (nint)e->Node, global));
        node->RemoveEvent(type, e->Param, (AtkEventListener*)addon, global);
    }

    private AtkEvent* FindAddonEvent(AtkResNode* node, AtkEventType type)
    {
        for (var e = node->AtkEventManager.Event; e != null; e = e->NextEvent)
            if (e->Listener == (AtkEventListener*)addon && e->State.EventType == type)
                return e;
        return null;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        HideMarkerTooltip();
        foreach (var handle in eventHandles)
            events.RemoveEvent(handle);

        panel->ToggleVisibility(false);
        previousButton->SetEnabledState(previousEnabled);
        nextButton->SetEnabledState(nextEnabled);
        filteredList->OwnerNode->AtkResNode.ToggleVisibility(originalFilteredVisibility);
        worldTree->OwnerNode->AtkResNode.ToggleVisibility(originalTreeVisibility);
        selector->DeselectItem();
        selector->List->SetItemLabels(0, null);
        filteredList->SetItemLabels(0, null);

        foreach (var e in nativeEvents)
            ((AtkResNode*)e.Node)->AddEvent(e.Type, e.Param, (AtkEventListener*)addon, (AtkResNode*)e.NodeParam, e.Global);
        regionLabels.Dispose();
        foreach (var region in regions)
            region.Labels.Dispose();
    }

    private static void SetVisible(AtkResNode* node, bool visible)
    {
        if (node->IsVisible() != visible)
            node->ToggleVisibility(visible);
    }

    private static AtkComponentBase* FindComponent(AtkUnitBase* addon, uint id, ComponentType kind)
    {
        var node = addon->GetNodeById(id);
        if (node == null || (int)node->Type < 1000)
            return null;
        var component = ((AtkComponentNode*)node)->Component;
        return component != null && component->OwnerNode != null && component->GetComponentType() == kind
            ? component : null;
    }

    private sealed class NativeLabels : IDisposable
    {
        private readonly string[] names;
        private readonly CStringPointer* labels;

        public NativeLabels(string[] names)
        {
            this.names = names;
            labels = (CStringPointer*)NativeMemory.AllocZeroed((nuint)names.Length, (nuint)sizeof(CStringPointer));
            for (int index = 0; index < names.Length; index++)
                labels[index] = new CStringPointer((byte*)Marshal.StringToCoTaskMemUTF8(names[index]));
        }

        public void Apply(AtkComponentList* list) => list->SetItemLabels((short)names.Length, labels);

        public void PaintMenu(AtkComponentList* list)
        {
            for (int index = 0; index < names.Length; index++)
            {
                var renderer = list->GetItemRenderer(index);
                if (renderer != null && renderer->ListItemIndex == index && renderer->ButtonTextNode != null &&
                    renderer->ButtonTextNode->NodeText.ToString() != names[index])
                    renderer->SetText(names[index]);
            }
        }

        public void Dispose()
        {
            for (int index = 0; index < names.Length; index++)
                Marshal.FreeCoTaskMem((nint)labels[index].Value);
            NativeMemory.Free(labels);
        }
    }
}
