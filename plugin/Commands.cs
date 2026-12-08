using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Input;
using Rhino.Input.Custom;
using EnzymeQuickLayers.Core;
using EnzymeQuickLayers.UI;

namespace EnzymeQuickLayers
{
  /// <summary>Opens the Quick Layers panel.</summary>
  public class EnzymeQuickLayersCommand : Command
  {
    public override string EnglishName => "EnzymeQuickLayers";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      Rhino.UI.Panels.OpenPanel(typeof(QuickLayersPanel).GUID);
      return Result.Success;
    }
  }

  /// <summary>
  /// Base for commands acting on "target" layers. Targets are, in order: layers of the selected
  /// objects; layers picked in the Quick Layers panel (when started from the panel); otherwise
  /// the user is asked to pick objects.
  /// </summary>
  public abstract class TargetLayerCommand : Command
  {
    protected abstract string Label { get; }
    protected abstract IDictionary<Guid, LayerFlags> Op(LayerModel m, List<Guid> targets);
    protected virtual bool PreferTargetsAsCurrent => true;

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var plug = EnzymeQuickLayersPlugin.Instance;
      var fromPanel = plug.PendingPanelTargets;
      plug.PendingPanelTargets = null;

      var targets = LayerOps.LayersOfSelection(doc);
      if (targets.Count == 0 && fromPanel != null && fromPanel.Count > 0) targets = fromPanel;
      if (targets.Count == 0)
      {
        var go = new GetObject();
        go.SetCommandPrompt($"Select objects whose layers to use for {Label}");
        go.GroupSelect = true;
        go.SubObjectSelect = false;
        go.EnablePreSelect(true, true);
        go.GetMultiple(1, 0);
        if (go.CommandResult() != Result.Success) return go.CommandResult();
        foreach (var r in go.Objects())
        {
          var o = r.Object();
          var l = o == null ? null : doc.Layers.FindIndex(o.Attributes.LayerIndex);
          if (l != null && !targets.Contains(l.Id)) targets.Add(l.Id);
        }
        doc.Objects.UnselectAll();
      }
      if (targets.Count == 0) return Result.Nothing;

      var err = plug.Run(doc, Label, m => Op(m, targets), PreferTargetsAsCurrent ? targets : null);
      if (err != null) { RhinoApp.WriteLine("Quick Layers: " + err); return Result.Nothing; }
      if (!PreferTargetsAsCurrent) { doc.Objects.UnselectAll(); doc.Views.Redraw(); } // hidden/locked objects shouldn't stay selected
      RhinoApp.WriteLine($"Quick Layers: {Label} – {Describe(doc, targets)}");
      return Result.Success;
    }

    static string Describe(RhinoDoc doc, List<Guid> ids)
    {
      var names = ids.Select(id => doc.Layers.FindId(id)?.FullPath).Where(n => n != null).ToList();
      return names.Count <= 3 ? string.Join(", ", names) : $"{names.Count} layers";
    }
  }

  public class HideCommand : TargetLayerCommand
  {
    public override string EnglishName => "EnzymeQLHide";
    protected override string Label => "Hide";
    protected override bool PreferTargetsAsCurrent => false;
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m, List<Guid> t) => LayerOps.Hide(m, t);
  }

  public class LockCommand : TargetLayerCommand
  {
    public override string EnglishName => "EnzymeQLLock";
    protected override string Label => "Lock";
    protected override bool PreferTargetsAsCurrent => false;
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m, List<Guid> t) => LayerOps.Lock(m, t);
  }

  public class IsolateCommand : TargetLayerCommand
  {
    public override string EnglishName => "EnzymeQLIsolate";
    protected override string Label => "Isolate";
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m, List<Guid> t) => LayerOps.Isolate(m, t);
  }

  public class LockOthersCommand : TargetLayerCommand
  {
    public override string EnglishName => "EnzymeQLLockOthers";
    protected override string Label => "Lock others";
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m, List<Guid> t) => LayerOps.LockOthers(m, t);
  }

  /// <summary>Base for commands that act on all layers.</summary>
  public abstract class AllLayersCommand : Command
  {
    protected abstract string Label { get; }
    protected abstract IDictionary<Guid, LayerFlags> Op(LayerModel m);

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      EnzymeQuickLayersPlugin.Instance.PendingPanelTargets = null;
      var err = EnzymeQuickLayersPlugin.Instance.Run(doc, Label, Op);
      if (err != null) { RhinoApp.WriteLine("Quick Layers: " + err); return Result.Nothing; }
      RhinoApp.WriteLine("Quick Layers: " + Label);
      return Result.Success;
    }
  }

  public class ShowAllCommand : AllLayersCommand
  {
    public override string EnglishName => "EnzymeQLShowAll";
    protected override string Label => "Show all";
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m) => LayerOps.ShowAll(m);
  }

  public class UnlockAllCommand : AllLayersCommand
  {
    public override string EnglishName => "EnzymeQLUnlockAll";
    protected override string Label => "Unlock all";
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m) => LayerOps.UnlockAll(m);
  }

  public class InvertCommand : AllLayersCommand
  {
    public override string EnglishName => "EnzymeQLInvert";
    protected override string Label => "Invert visibility";
    protected override IDictionary<Guid, LayerFlags> Op(LayerModel m) => LayerOps.Invert(m);
  }

  /// <summary>Steps back to the layer state before the last Quick Layers action.</summary>
  public class PreviousCommand : Command
  {
    public override string EnglishName => "EnzymeQLPrevious";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var plug = EnzymeQuickLayersPlugin.Instance;
      var label = plug.Peek(doc)?.Label;
      var err = plug.RestorePrevious(doc);
      if (err != null) { RhinoApp.WriteLine("Quick Layers: " + err); return Result.Nothing; }
      RhinoApp.WriteLine($"Quick Layers: back to the state before \"{label}\" ({plug.HistoryCount(doc)} more step(s) available)");
      return Result.Success;
    }
  }
}
