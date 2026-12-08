using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.DocObjects;

namespace EnzymeQuickLayers.Core
{
  /// <summary>
  /// Archicad-style "Suspend Groups" for Rhino.
  ///
  /// Rhino has no switch that makes groups unselectable as a whole, so suspending a group takes
  /// its objects out of it and records the membership on each object (a user string), so it can be
  /// restored later. The record keeps every group the object belonged to, in order, marking which
  /// ones are suspended, so resuming puts the object back into its groups in the same order
  /// (Rhino uses that order for nested groups). The record is saved in the .3dm, so a file saved
  /// while groups are suspended can still be resumed after reopening.
  /// </summary>
  public static class GroupSuspend
  {
    public const string Key = "EnzymeQL.SuspendedGroups";

    /// <summary>One group an object belongs to (or belonged to, when suspended).</summary>
    public sealed class Entry
    {
      public Guid Id;
      public string Name;
      public bool Suspended;
    }

    // ================================================================== record (de)serialisation
    // One line per group, in membership order:  S|A <tab> group id <tab> group name
    public static List<Entry> Read(ObjectAttributes a)
    {
      var list = new List<Entry>();
      var s = a?.GetUserString(Key);
      if (string.IsNullOrEmpty(s)) return list;
      foreach (var line in s.Split('\n'))
      {
        var p = line.TrimEnd('\r').Split(new[] { '\t' }, 3);
        if (p.Length < 3) continue;
        Guid.TryParse(p[1], out var id);
        list.Add(new Entry { Suspended = p[0] == "S", Id = id, Name = p[2] });
      }
      return list;
    }

    static void Write(ObjectAttributes a, List<Entry> entries)
    {
      if (entries == null || !entries.Any(e => e.Suspended)) { a.DeleteUserString(Key); return; }
      a.SetUserString(Key, string.Join("\n", entries.Select(e => (e.Suspended ? "S" : "A") + "\t" + e.Id + "\t" + e.Name)));
    }

    // ================================================================== document queries
    static IEnumerable<RhinoObject> AllObjects(RhinoDoc doc) =>
      doc.Objects.GetObjectList(new ObjectEnumeratorSettings
      {
        NormalObjects = true, LockedObjects = true, HiddenObjects = true,
        ActiveObjects = true, ReferenceObjects = false, IncludeLights = true,
        IncludeGrips = false, IncludePhantoms = false, DeletedObjects = false
      });

    /// <summary>Selected objects, including ones picked inside a group with Ctrl+Shift+click.</summary>
    public static List<RhinoObject> Selected(RhinoDoc doc) =>
      doc.Objects.GetObjectList(new ObjectEnumeratorSettings
      {
        NormalObjects = true, LockedObjects = true, HiddenObjects = false,
        ActiveObjects = true, ReferenceObjects = true, IncludeLights = true,
        IncludeGrips = false, SelectedObjectsFilter = true, SubObjectSelected = true
      }).Where(o => o.IsSelected(true) > 0).ToList();

    static Group GroupAt(RhinoDoc doc, int index)
    {
      var g = doc.Groups.FindIndex(index);
      return g == null || g.IsDeleted ? null : g;
    }

    /// <summary>Active (not suspended) groups the objects belong to, by index.</summary>
    public static HashSet<int> ActiveGroupsOf(RhinoDoc doc, IEnumerable<RhinoObject> objects)
    {
      var set = new HashSet<int>();
      foreach (var o in objects)
        foreach (var i in o.Attributes.GetGroupList() ?? new int[0])
          if (GroupAt(doc, i) != null) set.Add(i);
      return set;
    }

    /// <summary>Suspended groups the objects belonged to, by group id.</summary>
    public static HashSet<Guid> SuspendedGroupsOf(IEnumerable<RhinoObject> objects)
    {
      var set = new HashSet<Guid>();
      foreach (var o in objects)
        foreach (var e in Read(o.Attributes))
          if (e.Suspended) set.Add(e.Id);
      return set;
    }

    /// <summary>All suspended groups in the document: id → name.</summary>
    public static Dictionary<Guid, string> SuspendedInDocument(RhinoDoc doc)
    {
      var map = new Dictionary<Guid, string>();
      foreach (var o in AllObjects(doc))
        foreach (var e in Read(o.Attributes))
          if (e.Suspended && !map.ContainsKey(e.Id)) map[e.Id] = e.Name;
      return map;
    }

    /// <summary>Number of groups in the document that currently have members.</summary>
    public static int ActiveGroupCount(RhinoDoc doc) =>
      doc.Groups.Count == 0 ? 0 : ActiveGroupsOf(doc, AllObjects(doc)).Count;

    // ================================================================== operations
    /// <summary>
    /// Suspends groups. <paramref name="groups"/> null = every group in the document.
    /// Returns the number of groups suspended.
    /// </summary>
    public static int Suspend(RhinoDoc doc, ICollection<int> groups)
    {
      var suspended = new HashSet<int>();
      foreach (var o in AllObjects(doc).ToList())
      {
        var current = (o.Attributes.GetGroupList() ?? new int[0]).Where(i => GroupAt(doc, i) != null).ToList();
        var hit = current.Where(i => groups == null || groups.Contains(i)).ToList();
        if (hit.Count == 0) continue;

        var a = o.Attributes.Duplicate();
        var entries = Merge(doc, Read(a), current);
        foreach (var i in hit)
        {
          var id = GroupAt(doc, i).Id;
          foreach (var e in entries.Where(e => e.Id == id)) e.Suspended = true;
          a.RemoveFromGroup(i);
          suspended.Add(i);
        }
        Write(a, entries);
        doc.Objects.ModifyAttributes(o, a, true);
      }
      return suspended.Count;
    }

    /// <summary>
    /// Resumes groups. <paramref name="groupIds"/> null = every suspended group.
    /// Returns the number of groups restored.
    /// </summary>
    public static int Resume(RhinoDoc doc, ICollection<Guid> groupIds)
    {
      var resolved = new Dictionary<Guid, int>(); // group id → group index to put objects back into
      var restored = new HashSet<Guid>();
      foreach (var o in AllObjects(doc).ToList())
      {
        var entries = Read(o.Attributes);
        if (!entries.Any(e => e.Suspended && (groupIds == null || groupIds.Contains(e.Id)))) continue;

        var a = o.Attributes.Duplicate();
        // keep any groups the object joined while suspended, after the recorded ones
        var current = (a.GetGroupList() ?? new int[0]).Where(i => GroupAt(doc, i) != null).ToList();
        entries = Merge(doc, entries, current);

        foreach (var e in entries.Where(e => e.Suspended && (groupIds == null || groupIds.Contains(e.Id))))
        {
          e.Suspended = false;
          restored.Add(e.Id);
        }

        // rebuild membership in recorded order
        a.RemoveFromAllGroups();
        foreach (var e in entries.Where(e => !e.Suspended))
        {
          if (!resolved.TryGetValue(e.Id, out var index)) resolved[e.Id] = index = ResolveGroup(doc, e);
          if (index >= 0) a.AddToGroup(index);
        }
        Write(a, entries);
        doc.Objects.ModifyAttributes(o, a, true);
      }
      return restored.Count;
    }

    /// <summary>
    /// Adds groups the object is in now but that aren't in its record (e.g. joined while
    /// suspended), and drops active entries for groups it has since left.
    /// </summary>
    static List<Entry> Merge(RhinoDoc doc, List<Entry> recorded, List<int> current)
    {
      var currentIds = current.Select(i => GroupAt(doc, i)).Where(g => g != null).ToList();
      var result = recorded.Where(e => e.Suspended || currentIds.Any(g => g.Id == e.Id)).ToList();
      foreach (var g in currentIds)
        if (!result.Any(e => e.Id == g.Id)) result.Add(new Entry { Id = g.Id, Name = g.Name, Suspended = false });
      return result;
    }

    /// <summary>Finds the group for an entry, undeleting or recreating it if needed.</summary>
    static int ResolveGroup(RhinoDoc doc, Entry e)
    {
      // by id, including deleted groups (Rhino may delete a group once it's empty)
      for (int i = 0; i < doc.Groups.Count; i++)
      {
        var g = doc.Groups.FindIndex(i);
        if (g == null || g.Id != e.Id) continue;
        if (g.IsDeleted) doc.Groups.Undelete(i);
        return i;
      }
      // not in the table any more (e.g. purged on save): recreate under its old name if that's free
      var byName = string.IsNullOrEmpty(e.Name) ? null : doc.Groups.FindName(e.Name);
      int index = byName == null && !string.IsNullOrEmpty(e.Name) ? doc.Groups.Add(e.Name) : doc.Groups.Add();
      return index < 0 ? -1 : index; // later objects of the same group reuse it via Resume's cache
    }
  }
}
