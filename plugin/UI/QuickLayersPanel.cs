using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using Rhino.DocObjects.Tables;
using Rhino.UI;
using EnzymeQuickLayers.Core;

namespace EnzymeQuickLayers.UI
{
  [Guid("848ffe66-7f74-4725-ba98-04fc890a4ff6")]
  public class QuickLayersPanel : Panel, IPanel
  {
    const int ColOn = 0, ColLock = 1, ColSwatch = 2, ColName = 3;

    readonly TreeGridView _tree;
    readonly TextBox _filter = new TextBox { PlaceholderText = "Filter layers…" };
    readonly CheckBox _selOnly = new CheckBox { Text = "Selection only", ToolTip = "List only the layers of the selected objects" };
    readonly Button _prev = new Button { Text = "◀ Previous", ToolTip = "Go back to the layer state before the last Quick Layers action" };
    readonly DropDown _states = new DropDown { ToolTip = "Layer States saved in this file (same as Rhino's Layer State Manager)" };
    readonly CheckBox _stateCurrent = new CheckBox { Text = "Also restore current layer" };
    readonly Label _status = new Label { Text = "", Wrap = WrapMode.Word };
    readonly Label _groupStatus = new Label { Text = "", Wrap = WrapMode.Word };
    readonly ListBox _suspended = new ListBox { Height = 70, ToolTip = "Suspended groups. Double-click one to restore it." };

    readonly Dictionary<Guid, bool> _expanded = new Dictionary<Guid, bool>();
    readonly Dictionary<Guid, Color> _colors = new Dictionary<Guid, Color>();
    Dictionary<Guid, TreeGridItem> _items = new Dictionary<Guid, TreeGridItem>();
    string _signature;
    uint _docSerial;
    bool _dirty = true, _groupsDirty = true, _subscribed, _updating;

    public QuickLayersPanel(uint documentSerialNumber)
    {
      _docSerial = documentSerialNumber;
      var plug = EnzymeQuickLayersPlugin.Instance;
      _selOnly.Checked = plug.SelectionOnly;
      _stateCurrent.Checked = plug.RestoreCurrentWithState;

      // ---------------------------------------------------------------- layer list
      _tree = new TreeGridView { ShowHeader = true, AllowMultipleSelection = true, GridLines = GridLines.None, Height = 300 };
      _tree.Columns.Add(new GridColumn { HeaderText = "On", DataCell = new CheckBoxCell(ColOn), Editable = true, Width = 36, Resizable = false });
      _tree.Columns.Add(new GridColumn { HeaderText = "Lock", DataCell = new CheckBoxCell(ColLock), Editable = true, Width = 40, Resizable = false });
      var swatch = new DrawableCell();
      swatch.Paint += (o, e) =>
      {
        if (e.Item is TreeGridItem it && it.Tag is Guid id && _colors.TryGetValue(id, out var c))
        {
          var r = e.ClipRectangle; r.Inflate(-4, -4);
          e.Graphics.FillRectangle(c, r);
          e.Graphics.DrawRectangle(Colors.Gray, r);
        }
      };
      _tree.Columns.Add(new GridColumn { HeaderText = "", DataCell = swatch, Width = 22, Resizable = false });
      _tree.Columns.Add(new GridColumn { HeaderText = "Layer", DataCell = new TextBoxCell(ColName), Expand = true, Editable = false });

      _tree.CellEdited += OnCellEdited;
      _tree.Activated += (o, e) => { if (e.Item is TreeGridItem it && it.Tag is Guid id) MakeCurrent(id); };
      _tree.Expanded += (o, e) => { if (!_updating && e.Item is TreeGridItem it && it.Tag is Guid id) _expanded[id] = true; };
      _tree.Collapsed += (o, e) => { if (!_updating && e.Item is TreeGridItem it && it.Tag is Guid id) _expanded[id] = false; };
      _tree.ContextMenu = BuildContextMenu();

      _filter.TextChanged += (o, e) => Refresh(force: true);
      _selOnly.CheckedChanged += (o, e) => { plug.SelectionOnly = _selOnly.Checked == true; Refresh(force: true); };

      // ---------------------------------------------------------------- actions (Archicad Quick Layers)
      Button Cmd(string text, string command, string tip)
      {
        var b = new Button { Text = text, ToolTip = tip };
        b.Click += (o, e) => RunCommand(command);
        return b;
      }
      const string targetTip = "\nActs on the layers of the selected objects; if nothing is selected, on the layers picked in the list.";
      var actions = new TableLayout
      {
        Spacing = new Size(3, 3),
        Rows =
        {
          new TableRow(
            new TableCell(Cmd("Hide", "EnzymeQLHide", "Hide the layers of the selection" + targetTip), true),
            new TableCell(Cmd("Lock", "EnzymeQLLock", "Lock the layers of the selection" + targetTip), true),
            new TableCell(Cmd("Isolate", "EnzymeQLIsolate", "Show only the layers of the selection, hide all others" + targetTip), true),
            new TableCell(Cmd("Lock others", "EnzymeQLLockOthers", "Lock all layers except those of the selection" + targetTip), true)),
          new TableRow(
            new TableCell(Cmd("Show all", "EnzymeQLShowAll", "Turn every layer on"), true),
            new TableCell(Cmd("Unlock all", "EnzymeQLUnlockAll", "Unlock every layer"), true),
            new TableCell(Cmd("Invert", "EnzymeQLInvert", "Hidden layers become visible and visible ones hidden"), true),
            new TableCell(_prev, true))
        }
      };
      _prev.Click += (o, e) => RunCommand("EnzymeQLPrevious");

      // ---------------------------------------------------------------- layer states
      var restore = new Button { Text = "Restore", ToolTip = "Restore on/off and lock from the chosen Layer State" };
      var save = new Button { Text = "Save…", ToolTip = "Save the current on/off and lock state as a Layer State" };
      var del = new Button { Text = "Delete" };
      restore.Click += (o, e) => RestoreState();
      save.Click += (o, e) => SaveState();
      del.Click += (o, e) => DeleteState();
      _stateCurrent.CheckedChanged += (o, e) => plug.RestoreCurrentWithState = _stateCurrent.Checked == true;

      var states = new StackLayout
      {
        Spacing = 4,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Items =
        {
          new StackLayoutItem(_states),
          new StackLayout { Orientation = Orientation.Horizontal, Spacing = 3, Items = { restore, save, del } },
          _stateCurrent
        }
      };

      // ---------------------------------------------------------------- suspend groups (Archicad Alt+G)
      const string groupTip = "\nNothing selected: all groups. With a selection (whole groups, or objects picked with Ctrl+Shift+click): only their groups.";
      var suspendBtn = new Button { Text = "Suspend", ToolTip = "Suspend groups, so objects can be picked one by one" + groupTip };
      var resumeBtn = new Button { Text = "Resume", ToolTip = "Restore suspended groups" + groupTip };
      suspendBtn.Click += (o, e) => { RhinoApp.RunScript("_EnzymeQLSuspendGroups", false); _groupsDirty = _dirty = true; };
      resumeBtn.Click += (o, e) => { RhinoApp.RunScript("_EnzymeQLResumeGroups", false); _groupsDirty = _dirty = true; };
      _suspended.Activated += (o, e) =>
      {
        var doc = Doc;
        if (doc != null && _suspended.SelectedKey is string k && Guid.TryParse(k, out var id))
          GroupActions.Resume(doc, new List<Guid> { id });
        _groupsDirty = _dirty = true;
      };
      var groups = new StackLayout
      {
        Spacing = 4,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Items =
        {
          new TableLayout { Spacing = new Size(3, 0), Rows = { new TableRow(new TableCell(suspendBtn, true), new TableCell(resumeBtn, true)) } },
          _groupStatus,
          _suspended
        }
      };

      Content = new StackLayout
      {
        Padding = new Padding(6),
        Spacing = 6,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Items =
        {
          actions,
          new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(new TableCell(_filter, true), _selOnly) } },
          new StackLayoutItem(_tree, true),
          new GroupBox { Text = "Layer States", Content = states, Padding = new Padding(4) },
          new GroupBox { Text = "Groups", Content = groups, Padding = new Padding(4) },
          _status
        }
      };

      Subscribe();
      Refresh(force: true);
    }

    RhinoDoc Doc => RhinoDoc.FromRuntimeSerialNumber(_docSerial) ?? RhinoDoc.ActiveDoc;

    // ================================================================== events
    void Subscribe()
    {
      if (_subscribed) return;
      _subscribed = true;
      RhinoDoc.LayerTableEvent += OnLayerTable;
      RhinoDoc.SelectObjects += OnSelection;
      RhinoDoc.DeselectObjects += OnSelection;
      RhinoDoc.DeselectAllObjects += OnDeselectAll;
      RhinoDoc.EndOpenDocument += OnDocSwitch;
      RhinoDoc.NewDocument += OnDocSwitch;
      RhinoDoc.ActiveDocumentChanged += OnDocSwitch;
      RhinoApp.Idle += OnIdle;
      EnzymeQuickLayersPlugin.Instance.HistoryChanged += OnHistoryChanged;
      EnzymeQuickLayersPlugin.Instance.GroupsChanged += OnGroupsChanged;
      RhinoDoc.AddRhinoObject += OnObject;
      RhinoDoc.DeleteRhinoObject += OnObject;
      RhinoDoc.UndeleteRhinoObject += OnObject;
      RhinoDoc.ModifyObjectAttributes += OnAttributes;
      RhinoDoc.GroupTableEvent += OnGroupTable;
    }

    void Unsubscribe()
    {
      if (!_subscribed) return;
      _subscribed = false;
      RhinoDoc.LayerTableEvent -= OnLayerTable;
      RhinoDoc.SelectObjects -= OnSelection;
      RhinoDoc.DeselectObjects -= OnSelection;
      RhinoDoc.DeselectAllObjects -= OnDeselectAll;
      RhinoDoc.EndOpenDocument -= OnDocSwitch;
      RhinoDoc.NewDocument -= OnDocSwitch;
      RhinoDoc.ActiveDocumentChanged -= OnDocSwitch;
      RhinoApp.Idle -= OnIdle;
      EnzymeQuickLayersPlugin.Instance.HistoryChanged -= OnHistoryChanged;
      EnzymeQuickLayersPlugin.Instance.GroupsChanged -= OnGroupsChanged;
      RhinoDoc.AddRhinoObject -= OnObject;
      RhinoDoc.DeleteRhinoObject -= OnObject;
      RhinoDoc.UndeleteRhinoObject -= OnObject;
      RhinoDoc.ModifyObjectAttributes -= OnAttributes;
      RhinoDoc.GroupTableEvent -= OnGroupTable;
    }

    void OnLayerTable(object s, LayerTableEventArgs e) => _dirty = true;
    void OnSelection(object s, Rhino.DocObjects.RhinoObjectSelectionEventArgs e) => _dirty = true;
    void OnDeselectAll(object s, Rhino.DocObjects.RhinoDeselectAllObjectsEventArgs e) => _dirty = true;
    void OnDocSwitch(object s, DocumentEventArgs e) { _signature = null; _dirty = _groupsDirty = true; }
    void OnHistoryChanged(object s, EventArgs e) => _dirty = true;
    void OnGroupsChanged(object s, EventArgs e) => _dirty = _groupsDirty = true;
    void OnObject(object s, Rhino.DocObjects.RhinoObjectEventArgs e) => _dirty = _groupsDirty = true;
    void OnAttributes(object s, Rhino.DocObjects.RhinoModifyObjectAttributesEventArgs e) => _dirty = _groupsDirty = true;
    void OnGroupTable(object s, EventArgs e) => _dirty = _groupsDirty = true;

    void OnIdle(object s, EventArgs e)
    {
      if (!_dirty || !Visible) return;
      _dirty = false;
      try { Refresh(); } catch (Exception ex) { _status.Text = "Refresh failed: " + ex.Message; }
    }

    // ================================================================== list
    void Refresh(bool force = false)
    {
      var doc = Doc;
      if (doc == null) { _tree.DataStore = null; _items.Clear(); _status.Text = "No document"; return; }

      var m = new LayerModel(doc);
      var current = doc.Layers.CurrentLayer?.Id ?? Guid.Empty;
      var text = (_filter.Text ?? "").Trim();
      var selLayers = LayerOps.LayersOfSelection(doc);
      bool selOnly = _selOnly.Checked == true;
      bool flat = text.Length > 0 || selOnly;

      IEnumerable<Rhino.DocObjects.Layer> shown = m.Ordered;
      if (selOnly) { var set = new HashSet<Guid>(selLayers); shown = shown.Where(l => set.Contains(l.Id)); }
      if (text.Length > 0) shown = shown.Where(l => l.FullPath.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
      var list = shown.ToList();

      _colors.Clear();
      foreach (var l in m.Ordered) _colors[l.Id] = Color.FromArgb(l.Color.ToArgb());

      string Name(Rhino.DocObjects.Layer l) =>
        (flat ? l.FullPath : l.Name) + (l.Id == current ? "   ✓ current" : "") + (l.IsReference ? "   (reference)" : "");

      // structure signature: rebuilding the tree resets scrolling, so only do it when needed
      var sig = new StringBuilder(flat ? "F|" : "T|");
      foreach (var l in list) sig.Append(l.Id).Append(m.HasParent(l) ? l.ParentLayerId.ToString() : "").Append(';');

      _updating = true;
      try
      {
        if (!force && sig.ToString() == _signature && list.All(l => _items.ContainsKey(l.Id)))
        {
          foreach (var l in list)
          {
            var it = _items[l.Id];
            var on = m.EffOn[l.Id]; var lk = m.EffLocked[l.Id]; var nm = Name(l);
            if (!Equals(it.Values[ColOn], on) || !Equals(it.Values[ColLock], lk) || !Equals(it.Values[ColName], nm))
            {
              it.Values[ColOn] = on; it.Values[ColLock] = lk; it.Values[ColName] = nm;
              _tree.ReloadItem(it, false);
            }
          }
          _tree.Invalidate();
        }
        else
        {
          var selected = SelectedIds().FirstOrDefault();
          var root = new TreeGridItemCollection();
          _items = new Dictionary<Guid, TreeGridItem>();
          foreach (var l in list)
          {
            var it = new TreeGridItem(m.EffOn[l.Id], m.EffLocked[l.Id], null, Name(l)) { Tag = l.Id };
            if (!_expanded.TryGetValue(l.Id, out var exp)) _expanded[l.Id] = exp = l.IsExpanded;
            it.Expanded = exp;
            _items[l.Id] = it;
            if (!flat && m.HasParent(l) && _items.TryGetValue(l.ParentLayerId, out var parent)) parent.Children.Add(it);
            else root.Add(it);
          }
          _tree.DataStore = root;
          _signature = sig.ToString();
          if (selected != Guid.Empty && _items.TryGetValue(selected, out var sel)) _tree.SelectedItem = sel;
        }
      }
      finally { _updating = false; }

      // layer states
      var names = doc.NamedLayerStates.Names ?? new string[0];
      var keep = _states.SelectedValue as string;
      if (!names.SequenceEqual(_states.DataStore?.Cast<string>() ?? Enumerable.Empty<string>()))
      {
        _states.DataStore = names;
        _states.SelectedValue = names.Contains(keep) ? keep : names.FirstOrDefault();
      }

      int n = EnzymeQuickLayersPlugin.Instance.HistoryCount(doc);
      _prev.Enabled = n > 0;
      _prev.Text = n > 0 ? $"◀ Previous ({n})" : "◀ Previous";

      if (_groupsDirty) { _groupsDirty = false; RefreshGroups(doc); }

      int hidden = m.Ordered.Count(l => !m.EffOn[l.Id]), locked = m.Ordered.Count(l => m.EffLocked[l.Id]);
      _status.Text = $"{m.Ordered.Count} layers · {hidden} hidden · {locked} locked" +
                     (selLayers.Count > 0 ? $" · selection on {selLayers.Count} layer(s)" : "");
    }

    void RefreshGroups(RhinoDoc doc)
    {
      var susp = GroupSuspend.SuspendedInDocument(doc);
      int active = GroupSuspend.ActiveGroupCount(doc);
      _groupStatus.Text = susp.Count == 0
        ? (active == 0 ? "No groups in this file." : $"All {active} group(s) active.")
        : active == 0 ? $"All {susp.Count} group(s) suspended." : $"{susp.Count} suspended · {active} active.";
      var items = susp.OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                      .Select(kv => new ListItem { Text = string.IsNullOrEmpty(kv.Value) ? "(unnamed group)" : kv.Value, Key = kv.Key.ToString() })
                      .ToList();
      _suspended.Items.Clear();
      foreach (var it in items) _suspended.Items.Add(it);
      _suspended.Visible = items.Count > 0;
    }

    List<Guid> SelectedIds() =>
      (_tree.SelectedItems ?? Enumerable.Empty<object>()).OfType<TreeGridItem>().Select(i => i.Tag).OfType<Guid>().ToList();

    // ================================================================== editing
    void OnCellEdited(object sender, GridViewCellEventArgs e)
    {
      if (_updating || !(e.Item is TreeGridItem it) || !(it.Tag is Guid id)) return;
      var doc = Doc; if (doc == null) return;
      if (e.Column != ColOn && e.Column != ColLock) return;
      bool value = it.Values[e.Column] as bool? ?? false;

      // ticking a box on one of several picked rows applies it to all of them
      var ids = SelectedIds();
      if (!ids.Contains(id)) ids = new List<Guid> { id };

      string err = e.Column == ColOn
        ? EnzymeQuickLayersPlugin.Instance.Run(doc, value ? "Show" : "Hide", m => LayerOps.SetOn(m, ids, value), undoRecord: true)
        : EnzymeQuickLayersPlugin.Instance.Run(doc, value ? "Lock" : "Unlock", m => LayerOps.SetLocked(m, ids, value), undoRecord: true);
      if (err != null) _status.Text = err;
      _dirty = true;
    }

    void RunCommand(string command)
    {
      var doc = Doc; if (doc == null) return;
      EnzymeQuickLayersPlugin.Instance.PendingPanelTargets = SelectedIds();
      RhinoApp.RunScript("_" + command, false);
      _dirty = true;
    }

    void RunOnRows(string label, Func<LayerModel, List<Guid>, IDictionary<Guid, LayerFlags>> op, bool preferAsCurrent)
    {
      var doc = Doc; var ids = SelectedIds();
      if (doc == null || ids.Count == 0) return;
      var err = EnzymeQuickLayersPlugin.Instance.Run(doc, label, m => op(m, ids), preferAsCurrent ? ids : null, undoRecord: true);
      if (err != null) _status.Text = err;
      _dirty = true;
    }

    void MakeCurrent(Guid id)
    {
      var doc = Doc; var l = doc?.Layers.FindId(id);
      if (l == null) return;
      if (l.IsReference) { _status.Text = "Reference layers can't be made current."; return; }
      var ids = new List<Guid> { id };
      var err = EnzymeQuickLayersPlugin.Instance.Run(doc, "Make current", m =>
      {
        var w = LayerOps.SetOn(m, ids, true);
        foreach (var kv in LayerOps.SetLocked(m, ids, false)) w[kv.Key] = new LayerFlags(w.TryGetValue(kv.Key, out var f) ? f.On : kv.Value.On, false);
        return w;
      }, ids, undoRecord: true);
      if (err == null) doc.Layers.SetCurrentLayerIndex(l.Index, true);
      else _status.Text = err;
      _dirty = true;
    }

    void SelectObjectsOn(List<Guid> ids)
    {
      var doc = Doc; if (doc == null) return;
      doc.Objects.UnselectAll();
      int n = 0;
      foreach (var id in ids)
      {
        var l = doc.Layers.FindId(id);
        if (l == null) continue;
        foreach (var o in doc.Objects.FindByLayer(l) ?? new Rhino.DocObjects.RhinoObject[0])
          if (o.IsSelectable()) n += o.Select(true) > 0 ? 1 : 0;
      }
      doc.Views.Redraw();
      _status.Text = $"Selected {n} object(s)";
    }

    ContextMenu BuildContextMenu()
    {
      ButtonMenuItem Item(string text, Action a) { var i = new ButtonMenuItem { Text = text }; i.Click += (o, e) => a(); return i; }
      return new ContextMenu(
        Item("Make current", () => { var id = SelectedIds().FirstOrDefault(); if (id != Guid.Empty) MakeCurrent(id); }),
        Item("Select objects", () => SelectObjectsOn(SelectedIds())),
        new SeparatorMenuItem(),
        Item("Isolate", () => RunOnRows("Isolate", LayerOps.Isolate, true)),
        Item("Lock others", () => RunOnRows("Lock others", LayerOps.LockOthers, true)),
        new SeparatorMenuItem(),
        Item("Show", () => RunOnRows("Show", (m, ids) => LayerOps.SetOn(m, ids, true), false)),
        Item("Hide", () => RunOnRows("Hide", LayerOps.Hide, false)),
        Item("Lock", () => RunOnRows("Lock", LayerOps.Lock, false)),
        Item("Unlock", () => RunOnRows("Unlock", (m, ids) => LayerOps.SetLocked(m, ids, false), false)),
        new SeparatorMenuItem(),
        Item("Expand all", () => SetAllExpanded(true)),
        Item("Collapse all", () => SetAllExpanded(false)));
    }

    void SetAllExpanded(bool exp)
    {
      foreach (var id in _items.Keys.ToList()) _expanded[id] = exp;
      Refresh(force: true);
    }

    // ================================================================== layer states
    void RestoreState()
    {
      var doc = Doc; var name = _states.SelectedValue as string;
      if (doc == null || string.IsNullOrEmpty(name)) return;
      var plug = EnzymeQuickLayersPlugin.Instance;
      var snap = new LayerModel(doc).Snapshot("Layer State " + name);
      var props = RestoreLayerProperties.Visible | RestoreLayerProperties.Locked;
      if (_stateCurrent.Checked == true) props |= RestoreLayerProperties.Current;
      uint undo = doc.BeginUndoRecord("Quick Layers: restore " + name);
      bool ok;
      try { ok = doc.NamedLayerStates.Restore(name, props); }
      finally { doc.EndUndoRecord(undo); }
      if (ok) { plug.Push(doc, snap); doc.Views.Redraw(); _status.Text = $"Restored \"{name}\""; }
      else _status.Text = $"Couldn't restore \"{name}\"";
      _dirty = true;
    }

    void SaveState()
    {
      var doc = Doc; if (doc == null) return;
      var suggestion = _states.SelectedValue as string ?? "";
      if (!Dialogs.ShowEditBox("Save Layer State", "Name (an existing name is overwritten):", suggestion, false, out var name)) return;
      name = name?.Trim();
      if (string.IsNullOrEmpty(name)) return;
      doc.NamedLayerStates.Save(name);
      _status.Text = $"Saved \"{name}\"";
      _signature = null; Refresh(force: true);
      _states.SelectedValue = name;
    }

    void DeleteState()
    {
      var doc = Doc; var name = _states.SelectedValue as string;
      if (doc == null || string.IsNullOrEmpty(name)) return;
      if (MessageBox.Show(this, $"Delete the Layer State \"{name}\"?", "Quick Layers", MessageBoxButtons.YesNo, MessageBoxType.Question) != DialogResult.Yes) return;
      doc.NamedLayerStates.Delete(name);
      _status.Text = $"Deleted \"{name}\"";
      Refresh(force: true);
    }

    // ================================================================== IPanel
    public void PanelShown(uint documentSerialNumber, ShowPanelReason reason)
    {
      if (documentSerialNumber != 0) _docSerial = documentSerialNumber;
      Subscribe();
      _signature = null; _dirty = true;
    }

    public void PanelHidden(uint documentSerialNumber, ShowPanelReason reason) { }

    public void PanelClosing(uint documentSerialNumber, bool onCloseDocument) => Unsubscribe();
  }
}
