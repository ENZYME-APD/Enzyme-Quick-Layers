using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Commands;
using EnzymeQuickLayers.Core;

namespace EnzymeQuickLayers
{
  /// <summary>
  /// Archicad-style Suspend Groups. Nothing selected: acts on every group.
  /// Objects selected (whole groups, or single objects picked with Ctrl+Shift+click):
  /// acts only on the groups those objects belong to.
  /// </summary>
  public static class GroupActions
  {
    public enum Mode { Suspend, Resume, Toggle }

    public static Result Run(RhinoDoc doc, Mode mode)
    {
      var sel = GroupSuspend.Selected(doc);
      bool useSelection = sel.Count > 0;

      var activeSel = useSelection ? GroupSuspend.ActiveGroupsOf(doc, sel) : null;
      var suspendedSel = useSelection ? GroupSuspend.SuspendedGroupsOf(sel) : null;

      if (mode == Mode.Toggle)
      {
        if (useSelection) mode = activeSel.Count > 0 ? Mode.Suspend : Mode.Resume;
        else mode = GroupSuspend.SuspendedInDocument(doc).Count > 0 ? Mode.Resume : Mode.Suspend;
      }

      if (mode == Mode.Suspend && useSelection && activeSel.Count == 0)
        return Say("the selection isn't in any active group.", Result.Nothing);
      if (mode == Mode.Resume && useSelection && suspendedSel.Count == 0)
        return Say("the selection has no suspended groups.", Result.Nothing);

      uint undo = doc.BeginUndoRecord("Quick Layers: " + (mode == Mode.Suspend ? "Suspend groups" : "Resume groups"));
      int n;
      try
      {
        n = mode == Mode.Suspend
          ? GroupSuspend.Suspend(doc, useSelection ? activeSel : null)
          : GroupSuspend.Resume(doc, useSelection ? suspendedSel : null);
      }
      finally { doc.EndUndoRecord(undo); }

      EnzymeQuickLayersPlugin.Instance.RaiseGroupsChanged();
      doc.Views.Redraw();

      if (n == 0) return Say(mode == Mode.Suspend ? "no groups to suspend." : "no suspended groups.", Result.Nothing);
      var left = GroupSuspend.SuspendedInDocument(doc).Count;
      return Say(mode == Mode.Suspend
        ? $"suspended {n} group(s){(useSelection ? " of the selection" : "")}. Objects can now be picked one by one."
        : $"restored {n} group(s){(useSelection ? " of the selection" : "")}" + (left > 0 ? $"; {left} still suspended." : "."),
        Result.Success);
    }

    static Result Say(string msg, Result r) { RhinoApp.WriteLine("Quick Layers: " + msg); return r; }

    /// <summary>Resumes specific groups (from the panel list).</summary>
    public static void Resume(RhinoDoc doc, ICollection<Guid> ids)
    {
      uint undo = doc.BeginUndoRecord("Quick Layers: Resume groups");
      int n;
      try { n = GroupSuspend.Resume(doc, ids); }
      finally { doc.EndUndoRecord(undo); }
      EnzymeQuickLayersPlugin.Instance.RaiseGroupsChanged();
      doc.Views.Redraw();
      RhinoApp.WriteLine($"Quick Layers: restored {n} group(s).");
    }
  }

  public class SuspendGroupsCommand : Command
  {
    public override string EnglishName => "EnzymeQLSuspendGroups";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => GroupActions.Run(doc, GroupActions.Mode.Suspend);
  }

  public class ResumeGroupsCommand : Command
  {
    public override string EnglishName => "EnzymeQLResumeGroups";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => GroupActions.Run(doc, GroupActions.Mode.Resume);
  }

  /// <summary>One shortcut for both, like Archicad's Alt+G.</summary>
  public class ToggleGroupsCommand : Command
  {
    public override string EnglishName => "EnzymeQLToggleGroups";
    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => GroupActions.Run(doc, GroupActions.Mode.Toggle);
  }
}
