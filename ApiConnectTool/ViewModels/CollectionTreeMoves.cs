using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using ApiConnectTool.Models;

namespace ApiConnectTool.ViewModels;

/// <summary>Pure structural edits behind the navigator's moves and drag and drop: renumbering
/// sibling order, moving a folder (with everything inside it) to another parent or collection,
/// and reordering collections. Nothing here refreshes the tree or persists; the caller commits.</summary>
internal static class CollectionTreeMoves
{
    /// <summary>
    /// Renumbers SortOrder (0, 1, 2, ...) for every request in <paramref name="collection"/>
    /// sharing <paramref name="folderId"/>, ordered by current SortOrder. When
    /// <paramref name="pinnedItem"/> is given, it's pulled out of that order first and reinserted
    /// at <paramref name="pinnedIndex"/> before renumbering - used to place a moved/duplicated
    /// item at a specific position among its new siblings rather than wherever its prior
    /// SortOrder would otherwise sort it.
    /// </summary>
    public static void RenumberRequests(RequestCollection collection, Guid? folderId, RequestItem? pinnedItem = null, int pinnedIndex = 0) =>
        Renumber(collection.Requests.Where(r => r.FolderId == folderId).OrderBy(r => r.SortOrder).ToList(),
            pinnedItem, pinnedIndex, (request, order) => request.SortOrder = order);

    /// <summary>The folder counterpart of <see cref="RenumberRequests"/>: folders sharing
    /// <paramref name="parentFolderId"/>.</summary>
    public static void RenumberFolders(RequestCollection collection, Guid? parentFolderId, CollectionFolder? pinnedItem = null, int pinnedIndex = 0) =>
        Renumber(collection.Folders.Where(f => f.ParentFolderId == parentFolderId).OrderBy(f => f.SortOrder).ToList(),
            pinnedItem, pinnedIndex, (folder, order) => folder.SortOrder = order);

    private static void Renumber<T>(List<T> siblings, T? pinnedItem, int pinnedIndex, Action<T, int> setOrder) where T : class
    {
        if (pinnedItem is not null)
        {
            siblings.Remove(pinnedItem);
            siblings.Insert(Math.Clamp(pinnedIndex, 0, siblings.Count), pinnedItem);
        }

        for (var i = 0; i < siblings.Count; i++)
        {
            setOrder(siblings[i], i);
        }
    }

    /// <summary>The ids of <paramref name="folder"/> and every folder nested inside it.</summary>
    public static HashSet<Guid> SubtreeIds(RequestCollection collection, CollectionFolder folder)
    {
        var ids = new HashSet<Guid> { folder.Id };
        var added = true;
        while (added)
        {
            added = false;
            foreach (var candidate in collection.Folders)
            {
                if (candidate.ParentFolderId is { } parent && ids.Contains(parent) && ids.Add(candidate.Id)) added = true;
            }
        }

        return ids;
    }

    /// <summary>
    /// Moves <paramref name="folder"/> (from <paramref name="sourceCollection"/>) under
    /// <paramref name="targetParentFolderId"/> in <paramref name="targetCollection"/>, at
    /// <paramref name="targetIndex"/> among its new sibling folders. A move to another collection
    /// takes the folder's whole subtree and every request inside it along, keeping their ids.
    /// Returns false (changing nothing) when the target parent is the folder itself or nested
    /// inside it, or isn't a folder of the target collection.
    /// </summary>
    public static bool MoveFolder(RequestCollection sourceCollection, CollectionFolder folder,
        RequestCollection targetCollection, Guid? targetParentFolderId, int targetIndex)
    {
        var subtree = SubtreeIds(sourceCollection, folder);
        var sameCollection = ReferenceEquals(sourceCollection, targetCollection);
        if (targetParentFolderId is { } parentId &&
            ((sameCollection && subtree.Contains(parentId)) || targetCollection.Folders.All(f => f.Id != parentId)))
        {
            return false;
        }

        var sourceParentFolderId = folder.ParentFolderId;
        if (!sameCollection)
        {
            MoveWhere(sourceCollection.Folders, targetCollection.Folders, f => subtree.Contains(f.Id));
            MoveWhere(sourceCollection.Requests, targetCollection.Requests, r => r.FolderId is { } id && subtree.Contains(id));
        }

        folder.ParentFolderId = targetParentFolderId;
        RenumberFolders(targetCollection, targetParentFolderId, folder, targetIndex);
        if (!sameCollection || sourceParentFolderId != targetParentFolderId)
        {
            RenumberFolders(sourceCollection, sourceParentFolderId);
        }

        return true;
    }

    private static void MoveWhere<T>(ObservableCollection<T> source, ObservableCollection<T> target, Func<T, bool> predicate)
    {
        foreach (var item in source.Where(predicate).ToList())
        {
            source.Remove(item);
            target.Add(item);
        }
    }

    /// <summary>Moves a request to <paramref name="targetIndex"/> among the requests under
    /// <paramref name="targetFolderId"/> in <paramref name="targetCollection"/>, closing the gap it
    /// leaves behind. False when the request isn't in any of <paramref name="collections"/>.</summary>
    public static bool MoveRequest(IEnumerable<RequestCollection> collections, RequestItem request,
        RequestCollection targetCollection, Guid? targetFolderId, int targetIndex)
    {
        var sourceCollection = collections.FirstOrDefault(candidate => candidate.Requests.Contains(request));
        if (sourceCollection is null)
        {
            return false;
        }

        var sourceFolderId = request.FolderId;
        sourceCollection.Requests.Remove(request);
        request.FolderId = targetFolderId;
        targetCollection.Requests.Add(request);
        RenumberRequests(targetCollection, targetFolderId, request, targetIndex);
        if (!ReferenceEquals(sourceCollection, targetCollection) || sourceFolderId != targetFolderId)
        {
            RenumberRequests(sourceCollection, sourceFolderId);
        }

        return true;
    }

    /// <summary>Moves a request or folder <paramref name="offset"/> places among its siblings
    /// (Move Up / Move Down). False when it's already at that end or isn't found.</summary>
    public static bool MoveWithinSiblings(IEnumerable<RequestCollection> collections, object item, int offset)
    {
        foreach (var collection in collections)
        {
            if (item is RequestItem request && collection.Requests.Contains(request))
            {
                var siblings = collection.Requests.Where(r => r.FolderId == request.FolderId).OrderBy(r => r.SortOrder).ToList();
                var index = siblings.IndexOf(request) + offset;
                if (index < 0 || index >= siblings.Count) return false;
                RenumberRequests(collection, request.FolderId, request, index);
                return true;
            }

            if (item is CollectionFolder folder && collection.Folders.Contains(folder))
            {
                var siblings = collection.Folders.Where(f => f.ParentFolderId == folder.ParentFolderId).OrderBy(f => f.SortOrder).ToList();
                var index = siblings.IndexOf(folder) + offset;
                if (index < 0 || index >= siblings.Count) return false;
                RenumberFolders(collection, folder.ParentFolderId, folder, index);
                return true;
            }
        }

        return false;
    }

    /// <summary>Carries out a <see cref="DropPlan"/> for the dragged <paramref name="model"/>.</summary>
    public static bool Apply(ObservableCollection<RequestCollection> collections, object model, DropPlan plan) => model switch
    {
        RequestItem request => MoveRequest(collections, request, plan.Collection, plan.FolderId, plan.Index),
        CollectionFolder folder => collections.FirstOrDefault(c => c.Folders.Contains(folder)) is { } source &&
                                   MoveFolder(source, folder, plan.Collection, plan.FolderId, plan.Index),
        RequestCollection collection => MoveCollection(collections, collection, plan.Index),
        _ => false
    };

    /// <summary>Every place a request can be saved or moved to, in sidebar order: each
    /// collection's root followed by its folders depth-first.</summary>
    public static IReadOnlyList<SaveDestination> Destinations(IEnumerable<RequestCollection> collections)
    {
        var destinations = new List<SaveDestination>();
        foreach (var collection in collections)
        {
            destinations.Add(new SaveDestination(collection, null, collection.Name, collection.Name, 0));
            AddFolderDestinations(collection, null, collection.Name, 1, destinations);
        }

        return destinations;
    }

    private static void AddFolderDestinations(RequestCollection collection, Guid? parentFolderId, string parentPath, int depth, List<SaveDestination> destinations)
    {
        foreach (var folder in collection.Folders.Where(folder => folder.ParentFolderId == parentFolderId).OrderBy(folder => folder.SortOrder))
        {
            var path = $"{parentPath} / {folder.Name}";
            destinations.Add(new SaveDestination(collection, folder.Id, path, folder.Name, depth));
            AddFolderDestinations(collection, folder.Id, path, depth + 1, destinations);
        }
    }

    /// <summary>Where <paramref name="folder"/> can be moved to - every destination except the
    /// folder itself and its subfolders - and its current parent among them; null when the folder
    /// isn't in any collection.</summary>
    public static (IReadOnlyList<SaveDestination> Destinations, SaveDestination? Current)? FolderDestinations(
        IEnumerable<RequestCollection> collections, CollectionFolder folder)
    {
        var all = collections.ToList();
        var owner = all.FirstOrDefault(candidate => candidate.Folders.Contains(folder));
        if (owner is null) return null;

        var subtree = SubtreeIds(owner, folder);
        var destinations = Destinations(all)
            .Where(d => !(ReferenceEquals(d.Collection, owner) && d.FolderId is { } id && subtree.Contains(id))).ToList();
        return (destinations, destinations.FirstOrDefault(d => ReferenceEquals(d.Collection, owner) && d.FolderId == folder.ParentFolderId));
    }

    /// <summary>Copies <paramref name="folder"/> with its subfolders and requests (all with new
    /// ids, requests keeping their names) into the same parent, right after the original, and
    /// names the copy <paramref name="name"/>. Returns the copy.</summary>
    public static CollectionFolder DuplicateFolder(RequestCollection collection, CollectionFolder folder, string name)
    {
        var subtree = SubtreeIds(collection, folder);
        var idMap = subtree.ToDictionary(id => id, _ => Guid.NewGuid());
        var copies = collection.Folders.Where(f => subtree.Contains(f.Id)).Select(original => new CollectionFolder
        {
            Id = idMap[original.Id],
            Name = original.Name,
            SortOrder = original.SortOrder,
            Auth = original.Auth.Clone(false),
            ParentFolderId = ReferenceEquals(original, folder) ? folder.ParentFolderId : idMap[original.ParentFolderId!.Value]
        }).ToList();
        var requests = collection.Requests.Where(r => r.FolderId is { } id && subtree.Contains(id)).Select(original =>
        {
            var copy = original.Clone(newAssertionIds: true);
            copy.Id = Guid.NewGuid();
            copy.FolderId = idMap[original.FolderId!.Value];
            return copy;
        }).ToList();

        var root = copies.Single(copy => copy.Id == idMap[folder.Id]);
        root.Name = name;
        foreach (var copy in copies) collection.Folders.Add(copy);
        foreach (var copy in requests) collection.Requests.Add(copy);
        var position = collection.Folders.Where(f => f.ParentFolderId == folder.ParentFolderId && f != root)
            .OrderBy(f => f.SortOrder).ToList().IndexOf(folder) + 1;
        RenumberFolders(collection, folder.ParentFolderId, root, position);
        return root;
    }

    /// <summary>Moves <paramref name="collection"/> to <paramref name="targetIndex"/> in
    /// <paramref name="collections"/>, where the index counts the list without the moved one.</summary>
    public static bool MoveCollection(ObservableCollection<RequestCollection> collections, RequestCollection collection, int targetIndex)
    {
        var from = collections.IndexOf(collection);
        if (from < 0) return false;
        var to = Math.Clamp(targetIndex, 0, collections.Count - 1);
        if (from == to) return false;
        collections.Move(from, to);
        return true;
    }
}
