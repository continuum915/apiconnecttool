using System;
using System.Collections.Generic;
using System.Linq;
using ApiConnectTool.Models;

namespace ApiConnectTool.ViewModels;

/// <summary>Where a drop lands relative to the row under the pointer.</summary>
public enum DropPosition { Before, Into, After }

/// <summary>A drop the navigator accepts: the dragged item goes to <paramref name="Index"/> among
/// its new siblings under <paramref name="FolderId"/> (null for the top level) in
/// <paramref name="Collection"/>. For a dragged collection, <paramref name="Index"/> is its new
/// place in the collection list and <paramref name="FolderId"/> is unused.</summary>
public sealed record DropPlan(DropPosition Position, RequestCollection Collection, Guid? FolderId, int Index);

/// <summary>
/// The navigator's drag and drop rules, free of any UI. Items are tree nodes or the models they
/// show (CollectionTreeNode/RequestCollection, FolderTreeNode/CollectionFolder, RequestItem).
/// Within a parent the tree always lists folders before requests, so a request can only be
/// placed among requests and a folder among folders:
/// <list type="bullet">
/// <item>a request dropped on a request goes before or after it; on a folder or collection, to the end inside it;</item>
/// <item>a folder dropped on a folder goes before, after, or inside it (never into itself or its own subfolders); on a collection, to the end of its top level;</item>
/// <item>a collection dropped on a collection goes before or after it.</item>
/// </list>
/// Drops that would change nothing are refused, so the view shows no indicator for them.
/// </summary>
public static class NavigatorDropPlanner
{
    /// <summary>Unwraps a tree node to the model it shows.</summary>
    public static object? Model(object? item) => item switch
    {
        CollectionTreeNode node => node.Collection,
        FolderTreeNode node => node.Folder,
        _ => item
    };

    /// <summary>The drop position for a pointer at <paramref name="fraction"/> (0 = top, 1 =
    /// bottom) of <paramref name="target"/>'s row. Rows that can only take one kind of drop use
    /// the whole row for it; a folder dragged over a folder splits the row into thirds.</summary>
    public static DropPosition PositionFor(object dragged, object target, double fraction)
    {
        var halves = fraction < 0.5 ? DropPosition.Before : DropPosition.After;
        return (Model(dragged), Model(target)) switch
        {
            (RequestItem, RequestItem) => halves,
            (CollectionFolder, CollectionFolder) => fraction < 0.25 ? DropPosition.Before : fraction > 0.75 ? DropPosition.After : DropPosition.Into,
            (RequestCollection, _) => halves,
            _ => DropPosition.Into
        };
    }

    public static DropPlan? Plan(IReadOnlyList<RequestCollection> collections, object dragged, object target, double fraction) =>
        Plan(collections, dragged, target, PositionFor(dragged, target, fraction));

    /// <summary>The move a drop would make, or null when the drop isn't allowed or would change nothing.</summary>
    public static DropPlan? Plan(IReadOnlyList<RequestCollection> collections, object dragged, object target, DropPosition position)
    {
        var draggedModel = Model(dragged);
        var targetModel = Model(target);
        if (draggedModel is null || targetModel is null || ReferenceEquals(draggedModel, targetModel)) return null;

        return (draggedModel, targetModel, position) switch
        {
            (RequestItem request, RequestItem sibling, not DropPosition.Into) => PlaceRequestBeside(collections, request, sibling, position),
            (RequestItem request, CollectionFolder folder, DropPosition.Into) => PlaceRequestInside(collections, request, OwnerOf(collections, folder), folder.Id),
            (RequestItem request, RequestCollection collection, DropPosition.Into) => PlaceRequestInside(collections, request, collection, null),
            (CollectionFolder folder, CollectionFolder sibling, not DropPosition.Into) => PlaceFolderBeside(collections, folder, sibling, position),
            (CollectionFolder folder, CollectionFolder parent, DropPosition.Into) => PlaceFolderInside(collections, folder, OwnerOf(collections, parent), parent.Id),
            (CollectionFolder folder, RequestCollection collection, DropPosition.Into) => PlaceFolderInside(collections, folder, collection, null),
            (RequestCollection collection, RequestCollection sibling, not DropPosition.Into) => PlaceCollectionBeside(collections, collection, sibling, position),
            _ => null
        };
    }

    private static RequestCollection? OwnerOf(IReadOnlyList<RequestCollection> collections, RequestItem request) =>
        collections.FirstOrDefault(collection => collection.Requests.Contains(request));

    private static RequestCollection? OwnerOf(IReadOnlyList<RequestCollection> collections, CollectionFolder folder) =>
        collections.FirstOrDefault(collection => collection.Folders.Contains(folder));

    private static DropPlan? PlaceRequestBeside(IReadOnlyList<RequestCollection> collections, RequestItem request, RequestItem sibling, DropPosition position)
    {
        var source = OwnerOf(collections, request);
        var target = OwnerOf(collections, sibling);
        if (source is null || target is null) return null;

        var ordered = target.Requests.Where(r => r.FolderId == sibling.FolderId).OrderBy(r => r.SortOrder).ToList();
        var original = ordered.IndexOf(request);
        ordered.Remove(request);
        var index = ordered.IndexOf(sibling) + (position == DropPosition.After ? 1 : 0);
        return original == index ? null : new DropPlan(position, target, sibling.FolderId, index);
    }

    private static DropPlan? PlaceRequestInside(IReadOnlyList<RequestCollection> collections, RequestItem request, RequestCollection? target, Guid? folderId)
    {
        var source = OwnerOf(collections, request);
        if (source is null || target is null || (ReferenceEquals(source, target) && request.FolderId == folderId)) return null;
        return new DropPlan(DropPosition.Into, target, folderId, int.MaxValue);
    }

    private static DropPlan? PlaceFolderBeside(IReadOnlyList<RequestCollection> collections, CollectionFolder folder, CollectionFolder sibling, DropPosition position)
    {
        var source = OwnerOf(collections, folder);
        var target = OwnerOf(collections, sibling);
        if (source is null || target is null || IsInsideFolder(source, folder, target, sibling.ParentFolderId)) return null;

        var ordered = target.Folders.Where(f => f.ParentFolderId == sibling.ParentFolderId).OrderBy(f => f.SortOrder).ToList();
        var original = ordered.IndexOf(folder);
        ordered.Remove(folder);
        var index = ordered.IndexOf(sibling) + (position == DropPosition.After ? 1 : 0);
        return original == index ? null : new DropPlan(position, target, sibling.ParentFolderId, index);
    }

    private static DropPlan? PlaceFolderInside(IReadOnlyList<RequestCollection> collections, CollectionFolder folder, RequestCollection? target, Guid? parentFolderId)
    {
        var source = OwnerOf(collections, folder);
        if (source is null || target is null || IsInsideFolder(source, folder, target, parentFolderId) ||
            (ReferenceEquals(source, target) && folder.ParentFolderId == parentFolderId)) return null;
        return new DropPlan(DropPosition.Into, target, parentFolderId, int.MaxValue);
    }

    /// <summary>Whether <paramref name="parentFolderId"/> in <paramref name="target"/> is
    /// <paramref name="folder"/> itself or one of its subfolders.</summary>
    private static bool IsInsideFolder(RequestCollection source, CollectionFolder folder, RequestCollection target, Guid? parentFolderId) =>
        parentFolderId is { } id && ReferenceEquals(source, target) && CollectionTreeMoves.SubtreeIds(source, folder).Contains(id);

    private static DropPlan? PlaceCollectionBeside(IReadOnlyList<RequestCollection> collections, RequestCollection collection, RequestCollection sibling, DropPosition position)
    {
        var original = collections.ToList().IndexOf(collection);
        var ordered = collections.Where(c => !ReferenceEquals(c, collection)).ToList();
        if (original < 0 || !ordered.Contains(sibling)) return null;
        var index = ordered.IndexOf(sibling) + (position == DropPosition.After ? 1 : 0);
        return original == index ? null : new DropPlan(position, sibling, null, index);
    }
}
