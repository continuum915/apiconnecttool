using System;

namespace ApiConnectTool.Models;

/// <summary>How a request's timeout is chosen: its own value when set, else its collection's
/// default, else the Preferences default.</summary>
public static class RequestTimeouts
{
    /// <summary>The Preferences default out of the box, and the timeout every request stored
    /// before defaults existed.</summary>
    public const int FactoryDefaultSeconds = 30;

    /// <summary>The timeout, in seconds, a request without its own uses.</summary>
    public static int DefaultFor(RequestCollection? collection, Workspace? workspace) =>
        collection?.DefaultTimeoutSeconds is > 0 and var collectionDefault ? collectionDefault
        : workspace?.DefaultTimeoutSeconds is > 0 and var workspaceDefault ? workspaceDefault
        : FactoryDefaultSeconds;

    /// <summary>The localization key naming where the default for a request in
    /// <paramref name="collection"/> comes from: its collection settings, or Preferences.</summary>
    public static string DefaultSourceKey(RequestCollection? collection) => collection?.DefaultTimeoutSeconds is > 0
        ? "Str.Request.TimeoutFromCollection" : "Str.Request.TimeoutFromPreferences";

    /// <summary>The timeout <paramref name="request"/> is sent with.</summary>
    public static TimeSpan Resolve(RequestItem request, RequestCollection? collection, Workspace? workspace) =>
        TimeSpan.FromSeconds(request.TimeoutSeconds is > 0 and var own ? own : DefaultFor(collection, workspace));

    /// <summary>For data saved before defaults existed, where every request stored the then
    /// fixed 30 seconds: a request still at 30 switches to using the default (which is 30 unless
    /// changed), and any other value stays as the request's own. Returns true when it changed.</summary>
    public static bool AdoptDefault(RequestItem request)
    {
        if (request.TimeoutSeconds != FactoryDefaultSeconds) return false;
        request.TimeoutSeconds = null;
        return true;
    }
}
