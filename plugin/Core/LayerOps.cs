using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.DocObjects.Tables;

namespace EnzymeQuickLayers.Core
{
  /// <summary>
  /// A layer's own on/off and lock flags. Rhino layers are hierarchical: a layer is shown only
  /// when it and all its parents are on, and locked when it or any parent is locked. "Own"
  /// flags are what the layer would be if its parents were on/unlocked (Rhino's
  /// persistent visibility/locking).
  /// </summary>
  public struct LayerFlags
  {
    public bool On;
    public bool Locked;
    public LayerFlags(bool on, bool locked) { On = on; Locked = locked; }
  }

  /// <summary>Saved layer on/lock state plus the current layer, used for "Previous".</summary>
  public class LayerSnapshot
  {
    public Dictionary<Guid, LayerFlags> Flags = new Dictionary<Guid, LayerFlags>();
    public Guid Current;
    public string Label;
  }

  /// <summary>Hierarchy-aware view of the layer table.</summary>
  public class LayerModel
  {
    public readonly RhinoDoc Doc;
    public readonly List<Layer> Ordered;                 // parents before children
    public readonly Dictionary<Guid, Layer> ById;
    public readonly Dictionary<Guid, List<Guid>> Children = new Dictionary<Guid, List<Guid>>();
    public readonly Dictionary<Guid, bool> EffOn = new Dictionary<Guid, bool>();
    public readonly Dictionary<Guid, bool> EffLocked = new Dictionary<Guid, bool>();
    public readonly Dictionary<Guid, LayerFlags> Own = new Dictionary<Guid, LayerFlags>();

    public LayerModel(RhinoDoc doc)
    {
      Doc = doc;
      var live = doc.Layers.Where(l => l != null && !l.IsDeleted).ToList();
      ById = live.ToDictionary(l => l.Id);
      foreach (var l in live)
      {
        var p = HasParent(l) ? l.ParentLayerId : Guid.Empty;
        if (!Children.TryGetValue(p, out var list)) Children[p] = list = new List<Guid>();
        list.Add(l.Id);
      }
      foreach (var list in Children.Values) list.Sort((a, b) => ById[a].SortIndex.CompareTo(ById[b].SortIndex));

      Ordered = new List<Layer>();
      Walk(Guid.Empty);

      foreach (var l in Ordered)
      {
        bool parentOn = true, parentLocked = false;
        if (HasParent(l)) { parentOn = EffOn[l.ParentLayerId]; parentLocked = EffLocked[l.ParentLayerId]; }
        bool ownOn = parentOn ? l.IsVisible : l.GetPersistentVisibility();
        bool ownLocked = parentLocked ? l.GetPersistentLocking() : l.IsLocked;
        Own[l.Id] = new LayerFlags(ownOn, ownLocked);
        EffOn[l.Id] = parentOn && ownOn;
        EffLocked[l.Id] = parentLocked || ownLocked;
      }
    }

    void Walk(Guid parent)
    {
      if (!Children.TryGetValue(parent, out var kids)) return;
      foreach (var id in kids) { Ordered.Add(ById[id]); Walk(id); }
    }

    public bool HasParent(Layer l) => l.ParentLayerId != Guid.Empty && ById.ContainsKey(l.ParentLayerId);

    public int Depth(Layer l)
    {
      int d = 0;
      while (HasParent(l)) { l = ById[l.ParentLayerId]; d++; }
      return d;
    }

    public HashSet<Guid> Ancestors(IEnumerable<Guid> ids)
    {
      var set = new HashSet<Guid>();
      foreach (var id in ids)
      {
        if (!ById.TryGetValue(id, out var l)) continue;
        while (HasParent(l)) { if (!set.Add(l.ParentLayerId)) break; l = ById[l.ParentLayerId]; }
      }
      return set;
    }

    public HashSet<Guid> Descendants(IEnumerable<Guid> ids)
    {
      var set = new HashSet<Guid>();
      var stack = new Stack<Guid>(ids);
      while (stack.Count > 0)
        if (Children.TryGetValue(stack.Pop(), out var kids))
          foreach (var k in kids) if (set.Add(k)) stack.Push(k);
      return set;
    }

    public LayerSnapshot Snapshot(string label)
    {
      var cur = Doc.Layers.CurrentLayer;
      return new LayerSnapshot { Flags = new Dictionary<Guid, LayerFlags>(Own), Current = cur?.Id ?? Guid.Empty, Label = label };
    }
  }

  public static class LayerOps
  {
    /// <summary>Layers of the selected objects (block instances count as their own layer).</summary>
    public static List<Guid> LayersOfSelection(RhinoDoc doc)
    {
      var ids = new List<Guid>();
      foreach (var o in doc.Objects.GetSelectedObjects(false, false))
      {
        var l = doc.Layers.FindIndex(o.Attributes.LayerIndex);
        if (l != null && !ids.Contains(l.Id)) ids.Add(l.Id);
      }
      return ids;
    }

    /// <summary>
    /// Applies the given own-flags to the document (layers not in the map keep theirs).
    /// Makes sure the current layer stays visible and unlocked, switching it if needed.
    /// Returns null on success or a message explaining why nothing was changed.
    /// </summary>
    public static string Apply(RhinoDoc doc, IDictionary<Guid, LayerFlags> wanted, IEnumerable<Guid> preferredCurrent = null, Guid? forceCurrent = null)
    {
      var m = new LayerModel(doc);
      var own = new Dictionary<Guid, LayerFlags>(m.Own);
      foreach (var kv in wanted) if (own.ContainsKey(kv.Key)) own[kv.Key] = kv.Value;

      // resulting effective state
      var effOn = new Dictionary<Guid, bool>();
      var effLk = new Dictionary<Guid, bool>();
      foreach (var l in m.Ordered)
      {
        bool pOn = true, pLk = false;
        if (m.HasParent(l)) { pOn = effOn[l.ParentLayerId]; pLk = effLk[l.ParentLayerId]; }
        effOn[l.Id] = pOn && own[l.Id].On;
        effLk[l.Id] = pLk || own[l.Id].Locked;
      }
      bool Usable(Guid id) => effOn.TryGetValue(id, out var on) && on && !effLk[id] && !m.ById[id].IsReference;

      // the current layer can't be hidden or locked in Rhino
      var cur = doc.Layers.CurrentLayer;
      Guid newCurrent = Guid.Empty;
      if (forceCurrent.HasValue && m.ById.ContainsKey(forceCurrent.Value) && Usable(forceCurrent.Value)) newCurrent = forceCurrent.Value;
      else if (cur == null || !Usable(cur.Id))
      {
        newCurrent = (preferredCurrent ?? Enumerable.Empty<Guid>()).FirstOrDefault(Usable);
        if (newCurrent == Guid.Empty) newCurrent = m.Ordered.Select(l => l.Id).FirstOrDefault(Usable);
        if (newCurrent == Guid.Empty)
          return "At least one layer has to stay visible and unlocked (it becomes the current layer).";
      }
      // 1) turn on / unlock what will be visible and editable, parents first
      foreach (var src in m.Ordered)
      {
        var l = doc.Layers.FindId(src.Id);
        if (l == null) continue;
        if (effOn[src.Id] && !l.IsVisible) l.IsVisible = true;
        if (!effLk[src.Id] && l.IsLocked) l.IsLocked = false;
      }

      // 2) switch the current layer while nothing is hidden/locked under it yet
      if (newCurrent != Guid.Empty && (cur == null || cur.Id != newCurrent))
        doc.Layers.SetCurrentLayerIndex(m.ById[newCurrent].Index, true);

      // 3) everything else, parents first; Rhino cascades parent changes to sub-layers,
      //    and the persistent flags remember each sub-layer's own setting
      foreach (var src in m.Ordered)
      {
        var l = doc.Layers.FindId(src.Id);
        if (l == null) continue;
        var f = own[src.Id];
        if (l.IsVisible != effOn[src.Id]) l.IsVisible = effOn[src.Id];
        if (l.IsLocked != effLk[src.Id]) l.IsLocked = effLk[src.Id];
        if (m.HasParent(src))
        {
          if (l.GetPersistentVisibility() != f.On) l.SetPersistentVisibility(f.On);
          if (l.GetPersistentLocking() != f.Locked) l.SetPersistentLocking(f.Locked);
        }
      }
      return null;
    }

    // ------------------------------------------------------------------ operations
    // Each returns the own-flags to apply (only for layers that change).

    public static Dictionary<Guid, LayerFlags> Hide(LayerModel m, ICollection<Guid> targets) =>
      targets.Where(m.Own.ContainsKey).ToDictionary(id => id, id => new LayerFlags(false, m.Own[id].Locked));

    public static Dictionary<Guid, LayerFlags> Lock(LayerModel m, ICollection<Guid> targets) =>
      targets.Where(m.Own.ContainsKey).ToDictionary(id => id, id => new LayerFlags(m.Own[id].On, true));

    /// <summary>Show only the targets: ancestors are turned on, sub-layers keep their own setting, everything else is turned off.</summary>
    public static Dictionary<Guid, LayerFlags> Isolate(LayerModel m, ICollection<Guid> targets)
    {
      var up = m.Ancestors(targets);
      var down = m.Descendants(targets);
      var r = new Dictionary<Guid, LayerFlags>();
      foreach (var l in m.Ordered)
      {
        var f = m.Own[l.Id];
        bool on = targets.Contains(l.Id) || up.Contains(l.Id) ? true : down.Contains(l.Id) ? f.On : false;
        r[l.Id] = new LayerFlags(on, f.Locked);
      }
      return r;
    }

    /// <summary>Lock everything except the targets (and their parents, which must stay unlocked).</summary>
    public static Dictionary<Guid, LayerFlags> LockOthers(LayerModel m, ICollection<Guid> targets)
    {
      var up = m.Ancestors(targets);
      var down = m.Descendants(targets);
      var r = new Dictionary<Guid, LayerFlags>();
      foreach (var l in m.Ordered)
      {
        var f = m.Own[l.Id];
        bool locked = targets.Contains(l.Id) || up.Contains(l.Id) ? false : down.Contains(l.Id) ? f.Locked : true;
        r[l.Id] = new LayerFlags(f.On, locked);
      }
      return r;
    }

    public static Dictionary<Guid, LayerFlags> ShowAll(LayerModel m) =>
      m.Ordered.ToDictionary(l => l.Id, l => new LayerFlags(true, m.Own[l.Id].Locked));

    public static Dictionary<Guid, LayerFlags> UnlockAll(LayerModel m) =>
      m.Ordered.ToDictionary(l => l.Id, l => new LayerFlags(m.Own[l.Id].On, false));

    /// <summary>
    /// Hidden layers become visible and visible ones hidden. A parent that has to stay on for a
    /// newly shown sub-layer stays on.
    /// </summary>
    public static Dictionary<Guid, LayerFlags> Invert(LayerModel m)
    {
      var show = new HashSet<Guid>(m.Ordered.Where(l => !m.EffOn[l.Id]).Select(l => l.Id));
      show.UnionWith(m.Ancestors(show.ToList()));
      return m.Ordered.ToDictionary(l => l.Id, l => new LayerFlags(show.Contains(l.Id), m.Own[l.Id].Locked));
    }

    /// <summary>Set one layer's own visibility; turning a layer on also turns its parents on.</summary>
    public static Dictionary<Guid, LayerFlags> SetOn(LayerModel m, ICollection<Guid> ids, bool on)
    {
      var r = new Dictionary<Guid, LayerFlags>();
      foreach (var id in ids.Where(m.Own.ContainsKey)) r[id] = new LayerFlags(on, m.Own[id].Locked);
      if (on) foreach (var a in m.Ancestors(ids)) r[a] = new LayerFlags(true, m.Own[a].Locked);
      return r;
    }

    /// <summary>Set one layer's own lock; unlocking a layer also unlocks its parents.</summary>
    public static Dictionary<Guid, LayerFlags> SetLocked(LayerModel m, ICollection<Guid> ids, bool locked)
    {
      var r = new Dictionary<Guid, LayerFlags>();
      foreach (var id in ids.Where(m.Own.ContainsKey)) r[id] = new LayerFlags(m.Own[id].On, locked);
      if (!locked) foreach (var a in m.Ancestors(ids)) r[a] = new LayerFlags(m.Own[a].On, false);
      return r;
    }
  }
}
