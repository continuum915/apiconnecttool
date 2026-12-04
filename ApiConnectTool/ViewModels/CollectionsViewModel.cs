using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ApiConnectTool.Models;
using ApiConnectTool.Services;

namespace ApiConnectTool.ViewModels;

/// <summary>
/// Backs the sidebar's Collections panel: the workspace's collections, their tree projection,
/// and sidebar search. Owned by <see cref="MainWindowViewModel"/> the same way
/// <see cref="HistoryViewModel"/> is, and holds no reference back to it - everything that crosses
/// the boundary (persisting, opening a tab, closing tabs of removed requests, retitling tabs of
/// renamed requests, the Duplicate naming prompt) comes in through the constructor.
/// </summary>
public partial class CollectionsViewModel : ObservableObject
{
    private readonly ICollectionExportService _collectionExportService;
    private readonly ICurlImporter _curlImporter;
    private readonly IPostmanCollectionConverter _postmanCollectionConverter;
    private readonly IOpenApiImporter _openApiImporter;
    private readonly Func<Guid> _workspaceId;
    private readonly Func<bool> _persist;
    private readonly Action<RequestItem> _openRequest;
    private readonly Action<IReadOnlyCollection<Guid>> _requestsRemoved;
    private readonly Func<string, Task<string?>> _resolveDuplicateName;
    private readonly Action<RequestItem> _requestRenamed;

    [ObservableProperty] private string? _importExportMessage;
    [ObservableProperty] private string _searchText = string.Empty;
    /// <summary>The navigator's selected node: a CollectionTreeNode, FolderTreeNode or RequestItem.</summary>
    [ObservableProperty] private object? _selectedNode;

    public ObservableCollection<RequestCollection> Collections { get; }
    public ObservableCollection<CollectionTreeNode> Tree { get; } = new();
    public ObservableCollection<RequestItem> SearchResults { get; } = new();
    public bool IsSearchActive => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>Raised with the tree path (root first, the new node last) of a node just added
    /// from the sidebar or menus, so the view can expand its ancestors, select it and scroll to it.</summary>
    public event Action<IReadOnlyList<object>>? NodeAdded;

    /// <param name="collections">The workspace's collection list, used (and mutated) in place.</param>
    /// <param name="persist">Saves the workspace; returns false when the write failed.</param>
    /// <param name="openRequest">Opens (or activates) a tab for a request.</param>
    /// <param name="requestsRemoved">Told the ids of requests that no longer exist, so their tabs
    /// can be closed.</param>
    /// <param name="resolveDuplicateName">Asks for a duplicate's name given the proposed default;
    /// null means cancelled. When unset, the default is accepted.</param>
    /// <param name="requestRenamed">Told a saved request was renamed, so its open tabs can take
    /// the new name.</param>
    /// <param name="workspaceId">Supplies the current source workspace id for native exports.</param>
    public CollectionsViewModel(
        ObservableCollection<RequestCollection> collections,
        ICollectionExportService? collectionExportService = null,
        ICurlImporter? curlImporter = null,
        IPostmanCollectionConverter? postmanCollectionConverter = null,
        IOpenApiImporter? openApiImporter = null,
        Func<bool>? persist = null,
        Action<RequestItem>? openRequest = null,
        Action<IReadOnlyCollection<Guid>>? requestsRemoved = null,
        Func<string, Task<string?>>? resolveDuplicateName = null,
        Action<RequestItem>? requestRenamed = null,
        Func<Guid>? workspaceId = null)
    {
        Collections = collections ?? throw new ArgumentNullException(nameof(collections));
        _collectionExportService = collectionExportService ?? new CollectionExportService();
        _curlImporter = curlImporter ?? new CurlImporter();
        _postmanCollectionConverter = postmanCollectionConverter ?? new PostmanCollectionConverter();
        _openApiImporter = openApiImporter ?? new OpenApiImporter();
        _workspaceId = workspaceId ?? (() => Guid.Empty);
        _persist = persist ?? (() => true);
        _openRequest = openRequest ?? (_ => { });
        _requestsRemoved = requestsRemoved ?? (_ => { });
        _resolveDuplicateName = resolveDuplicateName ?? (name => Task.FromResult<string?>(name));
        _requestRenamed = requestRenamed ?? (_ => { });
        Refresh();
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearchActive));
        RefreshSearchResults();
    }

    /// <summary>Brings the tree and search results up to date with <see cref="Collections"/>.
    /// Called after every change to collection structure or content (including tab saves made
    /// outside this view model), so neither goes stale.</summary>
    public void Refresh()
    {
        RefreshTree();
        RefreshSearchResults();
    }

    /// <summary>Every place a request can be saved or moved to, in sidebar order: each
    /// collection's root followed by its folders depth-first.</summary>
    public IReadOnlyList<SaveDestination> GetSaveDestinations() => CollectionTreeMoves.Destinations(Collections);

    public SaveDestination? DestinationOf(RequestItem request, IReadOnlyList<SaveDestination> destinations)
    {
        var collection = Collections.FirstOrDefault(candidate => candidate.Requests.Contains(request));
        return destinations.FirstOrDefault(destination =>
            ReferenceEquals(destination.Collection, collection) && destination.FolderId == request.FolderId);
    }

    /// <summary>Set by the View to ask where to move a request: gets the request, every
    /// destination, and its current one; returns the chosen destination or null to cancel. When
    /// unset (e.g. in tests), Move to... does nothing.</summary>
    public Func<RequestItem, IReadOnlyList<SaveDestination>, SaveDestination?, Task<SaveDestination?>>? MoveDestinationPromptHandler { get; set; }

    /// <summary>Set by the View to ask where to move a folder, like
    /// <see cref="MoveDestinationPromptHandler"/>; the destinations offered never include the
    /// folder itself or its subfolders. When unset, folder Move to... does nothing.</summary>
    public Func<CollectionFolder, IReadOnlyList<SaveDestination>, SaveDestination?, Task<SaveDestination?>>? FolderMoveDestinationPromptHandler { get; set; }

    /// <summary>Set by the View to confirm a sidebar delete by item kind and display name.
    /// An unset handler refuses deletion.</summary>
    public Func<CollectionItemKind, string, Task<bool>>? DeleteConfirmationHandler { get; set; }

    /// <summary>Sidebar "Move to...": asks for a collection/folder and moves the request to the
    /// end of it. Picking the location it's already in is a no-op.</summary>
    [RelayCommand]
    private async Task MoveRequestToAsync(RequestItem? request)
    {
        if (request is null || MoveDestinationPromptHandler is null)
        {
            return;
        }

        var destinations = GetSaveDestinations();
        var current = DestinationOf(request, destinations);
        var chosen = await MoveDestinationPromptHandler(request, destinations, current);
        if (chosen is not null && !chosen.IsSameLocation(current))
        {
            MoveRequest(request, chosen.Collection, chosen.FolderId, int.MaxValue);
        }
    }

    [RelayCommand]
    private void MoveRequestUp(RequestItem? request) => MoveWithinSiblings(request, -1);

    [RelayCommand]
    private void MoveRequestDown(RequestItem? request) => MoveWithinSiblings(request, +1);

    /// <summary>Sidebar folder "Move to...": moves the folder, with everything in it, to the end
    /// of the chosen collection or folder.</summary>
    [RelayCommand]
    private async Task MoveFolderToAsync(CollectionFolder? folder)
    {
        if (folder is null || FolderMoveDestinationPromptHandler is null ||
            CollectionTreeMoves.FolderDestinations(Collections, folder) is not { } offer)
        {
            return;
        }

        var chosen = await FolderMoveDestinationPromptHandler(folder, offer.Destinations, offer.Current);
        if (chosen is not null && !chosen.IsSameLocation(offer.Current))
        {
            MoveFolder(folder, chosen.Collection, chosen.FolderId, int.MaxValue);
        }
    }

    [RelayCommand]
    private void MoveFolderUp(CollectionFolder? folder) => MoveWithinSiblings(folder, -1);

    [RelayCommand]
    private void MoveFolderDown(CollectionFolder? folder) => MoveWithinSiblings(folder, +1);

    private void MoveWithinSiblings(object? item, int offset)
    {
        if (item is not null && CollectionTreeMoves.MoveWithinSiblings(Collections, item, offset))
        {
            Commit();
        }
    }

    /// <summary>
    /// Moves a request to a (possibly different) collection and/or folder, inserting it at
    /// <paramref name="targetIndex"/> among its new siblings (requests sharing the same
    /// collection + FolderId) and renumbering that sibling group's SortOrder to match - the same
    /// path handles a cross-collection move, a cross-folder move, and a plain same-folder
    /// reorder. Backs the sidebar's Move to... / Move Up / Move Down actions and drag and drop.
    /// </summary>
    public void MoveRequest(RequestItem request, RequestCollection targetCollection, Guid? targetFolderId, int targetIndex)
    {
        if (CollectionTreeMoves.MoveRequest(Collections, request, targetCollection, targetFolderId, targetIndex))
        {
            Commit();
        }
    }

    /// <summary>Moves a folder, with its subfolders and requests, under
    /// <paramref name="parentFolderId"/> (null for the top level) of
    /// <paramref name="targetCollection"/> at <paramref name="targetIndex"/> among the folders
    /// there. Refused (returns false) when that parent is the folder itself or inside it.</summary>
    public bool MoveFolder(CollectionFolder folder, RequestCollection targetCollection, Guid? parentFolderId, int targetIndex)
    {
        var source = Collections.FirstOrDefault(candidate => candidate.Folders.Contains(folder));
        if (source is null || !CollectionTreeMoves.MoveFolder(source, folder, targetCollection, parentFolderId, targetIndex))
        {
            return false;
        }

        Commit();
        return true;
    }

    /// <summary>What dropping <paramref name="dragged"/> at <paramref name="fraction"/> of
    /// <paramref name="target"/>'s row would do, or null if that drop isn't allowed. Both are
    /// navigator tree items. See <see cref="NavigatorDropPlanner"/> for the rules.</summary>
    public DropPlan? PlanDrop(object dragged, object target, double fraction) =>
        NavigatorDropPlanner.Plan(Collections, dragged, target, fraction);

    /// <summary>Carries out a navigator drag and drop, then selects the moved item. Returns false
    /// when the drop isn't allowed.</summary>
    public bool Drop(object dragged, object target, double fraction)
    {
        var model = NavigatorDropPlanner.Model(dragged);
        if (model is null || PlanDrop(dragged, target, fraction) is not { } plan || !CollectionTreeMoves.Apply(Collections, model, plan))
        {
            return false;
        }

        Commit();
        RaiseNodeAdded(model);
        return true;
    }

    /// <summary>Places a newly saved snapshot without persisting. The caller owns the disk
    /// write and can invoke the returned action to undo placement if that write fails.</summary>
    public Action PlaceSavedRequest(RequestItem snapshot, string desiredName, SaveDestination? destination)
    {
        var collection = destination?.Collection ?? Collections.FirstOrDefault();
        var createdCollection = collection is null;
        if (collection is null)
        {
            collection = new RequestCollection { Name = "Requests" };
            Collections.Add(collection);
        }

        snapshot.Name = NextRequestName(collection, desiredName);
        snapshot.FolderId = destination?.FolderId;
        snapshot.SortOrder = collection.Requests.Count(request => request.FolderId == snapshot.FolderId);
        collection.Requests.Add(snapshot);
        Refresh();
        return () =>
        {
            collection.Requests.Remove(snapshot);
            if (createdCollection)
            {
                Collections.Remove(collection);
            }
            Refresh();
        };
    }

    /// <summary>Serializes a collection to the native ApiConnectTool export format (pure - the caller owns
    /// writing the returned text to a file).</summary>
    public string ExportCollection(RequestCollection collection, bool includeSecrets) =>
        _collectionExportService.Export(collection, _workspaceId(), includeSecrets);

    /// <summary>
    /// Parses a native ApiConnectTool export file and adds it as a new collection (fresh IDs throughout,
    /// name disambiguated against existing collections the same way AddCollection/
    /// DuplicateCollection already do) - never overwrites or merges into an existing collection.
    /// Throws <see cref="System.IO.InvalidDataException"/> for a malformed or too-new file; the
    /// caller is expected to catch and surface that.
    /// </summary>
    public void ImportCollection(string json)
    {
        var imported = _collectionExportService.Import(json);
        AddImportedCollection(imported);
    }

    /// <summary>
    /// Parses a pasted curl command and opens it as a new unsaved tab - the same "always a new
    /// tab, never reuses one already open" behavior as ResendFromHistory, since a freshly parsed
    /// request has no ties to any saved collection item yet. Throws
    /// <see cref="CurlImportException"/> for malformed/unsupported input; the caller is expected
    /// to catch and surface that.
    /// </summary>
    public void ImportFromCurl(string command)
    {
        var request = _curlImporter.Import(command);
        _openRequest(request);
    }

    /// <summary>Serializes a collection to a Postman Collection v2.1 document (pure - the caller
    /// owns writing the returned text to a file).</summary>
    public string ExportCollectionAsPostman(RequestCollection collection, bool includeSecrets) =>
        _postmanCollectionConverter.Export(collection, includeSecrets);

    /// <summary>The note to show after a Postman export, which cannot carry collection
    /// environments, or null when the collection has none.</summary>
    public static string? PostmanExportNote(RequestCollection collection) => collection.Environments.Count == 0 ? null
        : string.Format(System.Globalization.CultureInfo.CurrentCulture,
            ApiConnectTool.Services.Localization.AppLocalization.Get("Str.Export.PostmanEnvironmentsOmitted"), collection.Environments.Count);

    /// <summary>
    /// Parses a Postman Collection v2.1 document and adds it as a new collection (fresh IDs
    /// throughout, name disambiguated against existing collections), the same shape as
    /// <see cref="ImportCollection"/>. Throws <see cref="PostmanImportException"/> for a document
    /// that isn't a recognizable collection; the caller is expected to catch and surface that.
    /// </summary>
    public PostmanImportReport ImportPostmanCollection(string json)
    {
        var result = _postmanCollectionConverter.ImportWithReport(json);
        AddImportedCollection(result.Collection);
        ImportExportMessage = result.Report.ToUserMessage();
        return result.Report;
    }

    /// <summary>
    /// Parses an OpenAPI 3.x document and adds it as a new collection, the
    /// same shape as <see cref="ImportCollection"/>/<see cref="ImportPostmanCollection"/>. Throws
    /// <see cref="OpenApiImportException"/> for a document that isn't a recognizable OpenAPI spec;
    /// the caller is expected to catch and surface that.
    /// </summary>
    public OpenApiImportReport ImportOpenApiCollection(string json)
    {
        var result = _openApiImporter.ImportWithReport(json);
        var imported = result.Collection;
        AddImportedCollection(imported);
        return result.Report;
    }

    /// <summary>Set by the main window: reloads (or asks about) open tabs whose requests an import
    /// overwrote in place.</summary>
    public Func<IReadOnlyCollection<Guid>, Task>? RequestsReplaced { get; set; }

    /// <summary>Imports <paramref name="source"/> into <paramref name="target"/> by the merge rules,
    /// saves the workspace once, then lets open tabs of overwritten requests reload.</summary>
    public async Task<MergeResult> MergeImportAsync(RequestCollection source, RequestCollection target, IReadOnlySet<Guid> includedIds,
        bool overwrite, bool importEnvironments)
    {
        var result = CollectionMerge.Apply(source, target, includedIds, overwrite, importEnvironments);
        Commit();
        if (result.OverwrittenRequestIds.Count > 0 && RequestsReplaced is { } reload) await reload(result.OverwrittenRequestIds);
        return result;
    }

    /// <summary>Adds an imported collection (its name made unique) and saves the workspace once.</summary>
    public void AddImportedCollection(RequestCollection imported)
    {
        imported.Name = NextName(Collections.Select(c => c.Name), imported.Name);
        Collections.Add(imported);
        Commit();
    }

    [RelayCommand]
    private void AddCollection()
    {
        var collection = new RequestCollection { Name = NextName(Collections.Select(existing => existing.Name), "New Collection") };
        Collections.Add(collection);
        Commit();
        BeginRename(collection);
        RaiseNodeAdded(collection);
    }

    [RelayCommand]
    private async Task DeleteCollectionAsync(RequestCollection? collection)
    {
        if (collection is null || !Collections.Contains(collection) || DeleteConfirmationHandler is null ||
            !await DeleteConfirmationHandler(CollectionItemKind.Collection, collection.Name))
        {
            return;
        }

        _requestsRemoved(collection.Requests.Select(request => request.Id).ToList());
        Collections.Remove(collection);
        Commit();
    }

    [RelayCommand]
    private void AddRequest(RequestCollection? collection)
    {
        if (collection is null)
        {
            return;
        }

        var item = new RequestItem { Name = NextRequestName(collection, "New Request"), SortOrder = collection.Requests.Count };
        collection.Requests.Add(item);
        Commit();
        RaiseNodeAdded(item);
        _openRequest(item);
    }

    /// <summary>Adds a new request inside <paramref name="folder"/>, after its existing requests.</summary>
    [RelayCommand]
    private void AddRequestToFolder(CollectionFolder? folder)
    {
        var collection = folder is null ? null : Collections.FirstOrDefault(candidate => candidate.Folders.Contains(folder));
        if (folder is null || collection is null)
        {
            return;
        }

        var item = new RequestItem
        {
            Name = NextRequestName(collection, "New Request"),
            FolderId = folder.Id,
            SortOrder = collection.Requests.Count(request => request.FolderId == folder.Id)
        };
        collection.Requests.Add(item);
        Commit();
        RaiseNodeAdded(item);
        _openRequest(item);
    }

    private static void BeginRename(IRenamable item)
    {
        item.RenameOriginalName = item.Name;
        item.IsEditing = true;
    }

    private void RaiseNodeAdded(object model)
    {
        if (NodeAdded is { } handler && PathTo(model) is { } path) handler(path);
    }

    /// <summary>The tree nodes from a collection node down to the node showing
    /// <paramref name="model"/> (a RequestCollection, CollectionFolder or RequestItem), or null.</summary>
    public IReadOnlyList<object>? PathTo(object model) => NavigatorTreeSync.PathTo(Tree, model);

    [RelayCommand]
    private async Task DeleteRequestAsync(RequestItem? request)
    {
        if (request is null)
        {
            return;
        }

        var collection = Collections.FirstOrDefault(candidate => candidate.Requests.Contains(request));
        if (collection is null || DeleteConfirmationHandler is null ||
            !await DeleteConfirmationHandler(CollectionItemKind.Request, request.Name))
        {
            return;
        }

        _requestsRemoved([request.Id]);
        collection.Requests.Remove(request);
        Commit();
    }

    [RelayCommand]
    private async Task DuplicateRequestAsync(RequestItem? request)
    {
        if (request is null)
        {
            return;
        }

        var collection = Collections.FirstOrDefault(candidate => candidate.Requests.Contains(request));
        if (collection is null)
        {
            return;
        }

        var name = await _resolveDuplicateName($"Copy of {request.Name}");
        if (name is null)
        {
            return;
        }

        var copy = request.Clone(newAssertionIds: true);
        copy.Id = Guid.NewGuid();
        copy.Name = NextRequestName(collection, name);
        copy.FolderId = request.FolderId;

        var insertAt = collection.Requests.IndexOf(request) + 1;
        collection.Requests.Insert(insertAt, copy);
        CollectionTreeMoves.RenumberRequests(collection, copy.FolderId);
        Commit();
    }

    [RelayCommand]
    private void RenameRequest(RequestItem? request)
    {
        if (request is null)
        {
            return;
        }

        var trimmed = request.Name.Trim();
        request.Name = string.IsNullOrEmpty(trimmed) ? "Untitled Request" : trimmed;
        _requestRenamed(request);
        Commit();
    }

    /// <summary>Reverts an in-progress sidebar rename (Escape) for any renamable entity - kept
    /// here instead of in SidebarControl's code-behind so cancel semantics live alongside the
    /// commit path (RenameCollection/RenameFolder/RenameRequest) rather than mutating model state
    /// directly from the view.</summary>
    [RelayCommand]
    private void CancelRename(IRenamable? item)
    {
        if (item is null)
        {
            return;
        }

        item.Name = item.RenameOriginalName ?? item.Name;
        item.IsEditing = false;
    }

    [RelayCommand]
    private void AddFolder(RequestCollection? collection)
    {
        if (collection is null)
        {
            return;
        }

        var topLevelNames = collection.Folders.Where(f => f.ParentFolderId is null).Select(f => f.Name);
        var folder = new CollectionFolder
        {
            Name = NextName(topLevelNames, "New Folder"),
            SortOrder = collection.Folders.Count(f => f.ParentFolderId is null)
        };
        collection.Folders.Add(folder);
        Commit();
        BeginRename(folder);
        RaiseNodeAdded(folder);
    }

    /// <summary>Adds a new subfolder inside <paramref name="parent"/>, after its existing
    /// subfolders, and opens it for rename.</summary>
    [RelayCommand]
    private void AddSubfolder(CollectionFolder? parent)
    {
        var collection = parent is null ? null : Collections.FirstOrDefault(candidate => candidate.Folders.Contains(parent));
        if (parent is null || collection is null)
        {
            return;
        }

        var siblings = collection.Folders.Where(f => f.ParentFolderId == parent.Id).ToList();
        var folder = new CollectionFolder
        {
            Name = NextName(siblings.Select(f => f.Name), "New Folder"),
            ParentFolderId = parent.Id,
            SortOrder = siblings.Count
        };
        collection.Folders.Add(folder);
        Commit();
        BeginRename(folder);
        RaiseNodeAdded(folder);
    }

    /// <summary>Copies a folder with everything in it, right after the original, as
    /// "Copy of ..." (made unique among its sibling folders), and selects the copy.</summary>
    [RelayCommand]
    private void DuplicateFolder(CollectionFolder? folder)
    {
        var collection = folder is null ? null : Collections.FirstOrDefault(candidate => candidate.Folders.Contains(folder));
        if (folder is null || collection is null)
        {
            return;
        }

        var siblingNames = collection.Folders.Where(f => f.ParentFolderId == folder.ParentFolderId).Select(f => f.Name);
        var copy = CollectionTreeMoves.DuplicateFolder(collection, folder, NextName(siblingNames, $"Copy of {folder.Name}"));
        Commit();
        RaiseNodeAdded(copy);
    }

    [RelayCommand]
    private void RenameFolder(CollectionFolder? folder)
    {
        if (folder is null)
        {
            return;
        }

        var trimmed = folder.Name.Trim();
        folder.Name = string.IsNullOrEmpty(trimmed) ? "Untitled Folder" : trimmed;
        Commit();
    }

    /// <summary>
    /// Deleting a folder never deletes its contents - its requests and subfolders move up to the
    /// folder's own parent (the collection root for a top-level folder), matching the "don't
    /// silently destroy user data" posture used elsewhere in this codebase (e.g. workspace write
    /// recovery).
    /// </summary>
    [RelayCommand]
    private async Task DeleteFolderAsync(CollectionFolder? folder)
    {
        if (folder is null)
        {
            return;
        }

        var collection = Collections.FirstOrDefault(candidate => candidate.Folders.Contains(folder));
        if (collection is null || DeleteConfirmationHandler is null ||
            !await DeleteConfirmationHandler(CollectionItemKind.Folder, folder.Name))
        {
            return;
        }

        var parentId = folder.ParentFolderId;
        foreach (var request in collection.Requests.Where(r => r.FolderId == folder.Id))
        {
            request.FolderId = parentId;
        }

        foreach (var childFolder in collection.Folders.Where(f => f.ParentFolderId == folder.Id))
        {
            childFolder.ParentFolderId = parentId;
        }

        collection.Folders.Remove(folder);
        CollectionTreeMoves.RenumberRequests(collection, parentId);
        CollectionTreeMoves.RenumberFolders(collection, parentId);
        Commit();
    }

    [RelayCommand]
    private void RenameCollection(RequestCollection? collection)
    {
        if (collection is null)
        {
            return;
        }

        var trimmed = collection.Name.Trim();
        collection.Name = string.IsNullOrEmpty(trimmed) ? "Untitled Collection" : trimmed;
        Commit();
    }

    [RelayCommand]
    private void DuplicateCollection(RequestCollection? collection)
    {
        if (collection is null)
        {
            return;
        }

        var copy = new RequestCollection { Name = NextName(Collections.Select(c => c.Name), $"Copy of {collection.Name}"),
            Auth = collection.Auth.Clone(false), Variables = new(collection.Variables.Select(variable => variable.Clone())),
            DefaultTimeoutSeconds = collection.DefaultTimeoutSeconds };
        foreach (var environment in collection.Environments)
        {
            var environmentCopy = new RequestEnvironment { Name = environment.Name, IsProduction = environment.IsProduction,
                Variables = new(environment.Variables.Select(variable => variable.Clone())) };
            copy.Environments.Add(environmentCopy);
            if (collection.ActiveEnvironmentId == environment.Id) copy.ActiveEnvironmentId = environmentCopy.Id;
        }
        var folderIdMap = new Dictionary<Guid, Guid>();
        foreach (var folder in collection.Folders)
        {
            var folderCopy = new CollectionFolder { Name = folder.Name, SortOrder = folder.SortOrder, Auth = folder.Auth.Clone(false) };
            folderIdMap[folder.Id] = folderCopy.Id;
            copy.Folders.Add(folderCopy);
        }
        foreach (var folderCopy in copy.Folders)
        {
            var original = collection.Folders.First(f => folderIdMap[f.Id] == folderCopy.Id);
            folderCopy.ParentFolderId = original.ParentFolderId is { } parentId && folderIdMap.TryGetValue(parentId, out var mappedParentId)
                ? mappedParentId
                : null;
        }

        foreach (var request in collection.Requests)
        {
            var requestCopy = request.Clone(newAssertionIds: true);
            requestCopy.Id = Guid.NewGuid();
            requestCopy.FolderId = request.FolderId is { } folderId && folderIdMap.TryGetValue(folderId, out var mappedFolderId) ? mappedFolderId : null;
            copy.Requests.Add(requestCopy);
        }

        Collections.Add(copy);
        Commit();
    }

    /// <summary>Brings the tree and search up to date, then persists. A failed write is surfaced
    /// by the persist callback itself (the workspace save error), and the change stays in memory
    /// either way, so the result is not needed here.</summary>
    private void Commit()
    {
        Refresh();
        _persist();
    }

    internal static string NextRequestName(RequestCollection collection, string baseName) =>
        NextName(collection.Requests.Select(request => request.Name), baseName);

    internal static string NextName(IEnumerable<string> existingNames, string baseName)
    {
        var names = existingNames.ToHashSet();
        var name = baseName;
        var suffix = 1;
        while (names.Contains(name))
        {
            name = $"{baseName} {suffix++}";
        }

        return name;
    }

    /// <summary>
    /// Case-insensitive substring match over name, URL, and method, across every collection -
    /// no fuzzy search needed for v1. Recomputed on every keystroke and whenever the sidebar tree
    /// itself changes shape (add/delete/move) so results don't go stale mid-search.
    /// </summary>
    private void RefreshSearchResults()
    {
        SearchResults.Clear();
        var query = SearchText?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            return;
        }

        foreach (var request in Collections.SelectMany(collection => collection.Requests)
                     .Where(request => Matches(request, query)))
        {
            SearchResults.Add(request);
        }
    }

    private static bool Matches(RequestItem request, string query) =>
        request.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        request.Url.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        request.Method.Method.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reconciles Tree against Collections in place, reusing existing
    /// CollectionTreeNode/FolderTreeNode instances by id instead of clearing and rebuilding.
    /// Refresh runs after nearly every command, so a clear+rebuild here was destroying and
    /// recreating every node on every edit, which collapsed the sidebar's expand state (Avalonia
    /// tracks it by item identity) and, for the Enter-to-commit rename path, tore down the very
    /// TextBox that was still mid-dispatch of its own KeyDown event.</summary>
    private void RefreshTree()
    {
        NavigatorTreeSync.SyncByKey(Tree, Collections,
            collection => collection.Id,
            node => node.Collection.Id,
            collection => new CollectionTreeNode(collection));

        foreach (var node in Tree)
        {
            node.RefreshActiveEnvironment();
            SyncFolderLevel(node.Requests, node.Folders, node.Children, node.Collection, parentFolderId: null);
        }
    }

    private static void SyncFolderLevel(
        ObservableCollection<RequestItem> requestsNode,
        ObservableCollection<FolderTreeNode> foldersNode,
        ObservableCollection<object> childrenNode,
        RequestCollection collection,
        Guid? parentFolderId)
    {
        // Requests are their own sidebar nodes, and a save replaces the RequestItem instance
        // under the same Id - so match on identity too, or the row keeps the pre-save object and
        // reopening it shows the old version.
        NavigatorTreeSync.SyncByKey(requestsNode,
            collection.Requests.Where(request => request.FolderId == parentFolderId).OrderBy(request => request.SortOrder).ToList(),
            request => request.Id, request => request.Id, request => request,
            isCurrent: (node, request) => ReferenceEquals(node, request));

        NavigatorTreeSync.SyncByKey(foldersNode,
            collection.Folders.Where(folder => folder.ParentFolderId == parentFolderId).OrderBy(folder => folder.SortOrder).ToList(),
            folder => folder.Id, node => node.Folder.Id, folder => new FolderTreeNode(folder));

        NavigatorTreeSync.SyncChildren(childrenNode, [.. foldersNode, .. requestsNode]);

        foreach (var folderNode in foldersNode)
        {
            SyncFolderLevel(folderNode.Requests, folderNode.Folders, folderNode.Children, collection, folderNode.Folder.Id);
        }
    }
}
