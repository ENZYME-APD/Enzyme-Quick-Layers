using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.PlugIns;
using EnzymeQuickLayers.Core;
using EnzymeQuickLayers.UI;

namespace EnzymeQuickLayers
{
  public class EnzymeQuickLayersPlugin : PlugIn
  {
    public const int MaxHistory = 30;

    public EnzymeQuickLayersPlugin() { Instance = this; }
    public static EnzymeQuickLayersPlugin Instance { get; private set; }

    public override PlugInLoadTime LoadTime => PlugInLoadTime.AtStartup;

    /// <summary>Layers picked in the panel list, handed to the next command started from the panel.</summary>
    internal List<Guid> PendingPanelTargets;

    /// <summary>Raised after a Quick Layers action, so panels can refresh their "Previous" button.</summary>
    public event EventHandler HistoryChanged;

    /// <summary>Raised after groups are suspended or resumed.</summary>
    public event EventHandler GroupsChanged;
    internal void RaiseGroupsChanged() => GroupsChanged?.Invoke(this, EventArgs.Empty);

    readonly Dictionary<uint, List<LayerSnapshot>> _history = new Dictionary<uint, List<LayerSnapshot>>();

    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
      Icon icon = null;
      try
      {
        using (var s = GetType().Assembly.GetManifestResourceStream("EnzymeQuickLayers.EmbeddedResources.plugin-utility.ico"))
          if (s != null) icon = new Icon(s);
      }
      catch { /* icon is optional */ }
      Rhino.UI.Panels.RegisterPanel(this, typeof(QuickLayersPanel), "Quick Layers", icon ?? SystemIcons.Application);
      RhinoDoc.CloseDocument += (o, e) => _history.Remove(e.Document.RuntimeSerialNumber);
      return LoadReturnCode.Success;
    }

    // ------------------------------------------------------------------ previous-state history
    public void Push(RhinoDoc doc, LayerSnapshot snap)
    {
      if (!_history.TryGetValue(doc.RuntimeSerialNumber, out var list)) _history[doc.RuntimeSerialNumber] = list = new List<LayerSnapshot>();
      list.Add(snap);
      if (list.Count > MaxHistory) list.RemoveAt(0);
      HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public LayerSnapshot Peek(RhinoDoc doc) =>
      doc != null && _history.TryGetValue(doc.RuntimeSerialNumber, out var l) && l.Count > 0 ? l[l.Count - 1] : null;

    public int HistoryCount(RhinoDoc doc) =>
      doc != null && _history.TryGetValue(doc.RuntimeSerialNumber, out var l) ? l.Count : 0;

    public LayerSnapshot Pop(RhinoDoc doc)
    {
      var s = Peek(doc);
      if (s != null) _history[doc.RuntimeSerialNumber].RemoveAt(_history[doc.RuntimeSerialNumber].Count - 1);
      HistoryChanged?.Invoke(this, EventArgs.Empty);
      return s;
    }

    /// <summary>
    /// Runs a layer change: remembers the current state for "Previous", applies, redraws.
    /// Returns null on success, otherwise the reason it was refused.
    /// </summary>
    public string Run(RhinoDoc doc, string label, Func<LayerModel, IDictionary<Guid, LayerFlags>> op,
                      IEnumerable<Guid> preferredCurrent = null, bool undoRecord = false)
    {
      var model = new LayerModel(doc);
      var wanted = op(model);
      if (wanted == null || wanted.Count == 0) return "Nothing to change.";
      var snap = model.Snapshot(label);

      uint undo = undoRecord ? doc.BeginUndoRecord("Quick Layers: " + label) : 0;
      string err;
      try { err = LayerOps.Apply(doc, wanted, preferredCurrent); }
      finally { if (undo != 0) doc.EndUndoRecord(undo); }

      if (err == null)
      {
        if (!Same(snap, new LayerModel(doc).Snapshot(label))) Push(doc, snap);
        doc.Views.Redraw();
      }
      return err;
    }

    static bool Same(LayerSnapshot a, LayerSnapshot b) =>
      a.Current == b.Current && a.Flags.Count == b.Flags.Count &&
      a.Flags.All(kv => b.Flags.TryGetValue(kv.Key, out var f) && f.On == kv.Value.On && f.Locked == kv.Value.Locked);

    /// <summary>Restores the last remembered state.</summary>
    public string RestorePrevious(RhinoDoc doc, bool undoRecord = false)
    {
      var snap = Peek(doc);
      if (snap == null) return "No previous layer state.";
      uint undo = undoRecord ? doc.BeginUndoRecord("Quick Layers: Previous") : 0;
      string err;
      try { err = LayerOps.Apply(doc, snap.Flags, null, snap.Current); }
      finally { if (undo != 0) doc.EndUndoRecord(undo); }
      if (err == null) { Pop(doc); doc.Views.Redraw(); }
      return err;
    }

    // ------------------------------------------------------------------ settings
    public bool SelectionOnly { get => Settings.GetBool("SelectionOnly", false); set => Settings.SetBool("SelectionOnly", value); }
    public bool RestoreCurrentWithState { get => Settings.GetBool("RestoreCurrent", false); set => Settings.SetBool("RestoreCurrent", value); }
  }
}
