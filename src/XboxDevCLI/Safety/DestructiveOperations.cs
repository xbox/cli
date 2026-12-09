// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;

namespace XboxDevCLI.Safety;

/// <summary>
/// Identifies PlayFab operations that remove something, or replace something in a way that can't
/// be put back and can break what's live, such as deleting a title, shutting down a server
/// session, or rolling over registry credentials. They must not run without explicit
/// confirmation from the user.
/// </summary>
/// <remarks>
/// The CLI is designed to be driven by automation, including AI agents. These
/// operations are irreversible and can wipe an entire title, studio, or namespace,
/// or force-terminate an active game server session, so they are gated behind an
/// explicit, hard-coded confirmation step to prevent an agent from performing them
/// without the user's deliberate authorization.
/// </remarks>
internal static class DestructiveOperations
{
    /// <summary>
    /// Operation-name prefixes that denote a catastrophic, irreversible action.
    /// "Delete*" permanently wipes persisted data; "Shutdown*" force-terminates a
    /// running multiplayer server session. Both are irreversible.
    /// </summary>
    private static readonly string[] DestructivePrefixes = { "Delete", "Shutdown" };

    /// <summary>
    /// Other operations with the same effect. Rolling over credentials breaks every pipeline that
    /// uses the old ones; untagging removes an image tag, which only a new push restores; updating a
    /// build's regions can shut down servers hosting players; unregistering a function stops its
    /// trigger, and the CLI can register only HTTP triggers again.
    /// </summary>
    private static readonly HashSet<string> DestructiveOperationNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "RolloverContainerRegistryCredentials",
        "UntagContainerImage",
        "UpdateBuildRegions",
        "UnregisterFunction",
    };

    /// <summary>
    /// Destructive operations whose direct target, what they delete, shut down, or replace, is a
    /// context value rather than something named in the request body, with the option that names
    /// it. Their target has to come from the command line: saved context and environment variables
    /// don't count, because another session or a shell profile can change them unseen.
    /// </summary>
    private static readonly Dictionary<string, ContextTarget[]> ContextTargets =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["DeleteTitle"] = [new("--playfab-title-id")],

            // The request names nothing else, so rolling over takes the title's credentials.
            ["RolloverContainerRegistryCredentials"] = [new("--playfab-title-id")],

            // Appending is the default and leaves the policy in place; overwriting replaces the
            // title's whole API access policy, and a wrong one can lock every player out.
            ["UpdatePolicy"] = [new("--playfab-title-id", Mode: "--overwrite")],

            // `file delete --entity title` deletes the title's own files, and takes the title's ID
            // from the title the request is sent to. `file delete --player` with any form but
            // title/ looks the player up in that title, so the title decides whose files go.
            ["DeleteFiles"] =
            [
                new("--playfab-title-id", Mode: "--entity title"),
                new("--playfab-title-id", Mode: "--player"),
            ],
        };

    /// <summary>
    /// Base URI used only to canonicalize relative API paths during classification. It is never
    /// contacted; the <c>.invalid</c> TLD is reserved and guaranteed not to resolve.
    /// </summary>
    private static readonly Uri NormalizationBase = new("https://placeholder.invalid/", UriKind.Absolute);

    /// <summary>
    /// Returns <c>true</c> when the supplied PlayFab API path corresponds to a
    /// destructive operation.
    /// </summary>
    /// <remarks>
    /// Detection is based on the operation name (the final segment of the path): an operation
    /// whose name begins with <c>Delete</c> or <c>Shutdown</c>, or is one of
    /// <see cref="DestructiveOperationNames"/>.
    /// </remarks>
    public static bool IsDestructive(string? apiPath)
    {
        if (string.IsNullOrWhiteSpace(apiPath))
        {
            return false;
        }

        var operation = GetOperationName(apiPath);
        if (DestructiveOperationNames.Contains(operation))
        {
            return true;
        }

        foreach (var prefix in DestructivePrefixes)
        {
            if (operation.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <c>true</c> when the request is destructive: its operation is, or it's an
    /// <c>/Admin/UpdatePolicy</c> whose body sets <c>OverwritePolicy</c>, which removes every
    /// statement the body leaves out.
    /// </summary>
    public static bool IsDestructive(string? apiPath, string? jsonBody) =>
        IsDestructive(apiPath) || OverwritesPolicy(apiPath, jsonBody);

    /// <summary>
    /// Whether <paramref name="jsonBody"/> might ask <c>/Admin/UpdatePolicy</c> to replace the whole
    /// policy. It fails closed, since the service might read leniently what this can't: any spelling
    /// of the field with any value but <c>false</c> or <c>null</c> counts, and so does a body that
    /// isn't valid JSON.
    /// </summary>
    internal static bool OverwritesPolicy(string? apiPath, string? jsonBody)
    {
        if (string.IsNullOrWhiteSpace(apiPath) || string.IsNullOrWhiteSpace(jsonBody)
            || !GetOperationName(apiPath).Equals("UpdatePolicy", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(jsonBody);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.EnumerateObject().Any(property =>
                    property.Name.Equals("OverwritePolicy", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind is not (JsonValueKind.False or JsonValueKind.Null));
        }
        catch (JsonException)
        {
            return true;
        }
    }

    /// <summary>
    /// Returns whether an API path is read-only: only <c>Get*</c>, <c>List*</c>, and
    /// <c>Search*</c> operations are safe. The
    /// operation is read the way the request will reach it, so a query or fragment such as
    /// <c>/Admin/SetTitleData?next=/GetTitleData</c> can't make a write look like a read.
    /// </summary>
    public static bool IsReadOnly(string? apiPath)
    {
        if (string.IsNullOrWhiteSpace(apiPath))
        {
            return false;
        }

        var operation = GetOperationName(apiPath);

        return operation.StartsWith("Get", StringComparison.OrdinalIgnoreCase) ||
            operation.StartsWith("List", StringComparison.OrdinalIgnoreCase) ||
            operation.StartsWith("Search", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the context values <paramref name="apiPath"/> destructively acts on directly, such as
    /// <c>--playfab-title-id</c> for <c>/Admin/DeleteTitle</c>, each with the mode it applies in, or
    /// none.
    /// </summary>
    public static IReadOnlyList<ContextTarget> GetContextTargets(string? apiPath) =>
        string.IsNullOrWhiteSpace(apiPath)
            ? []
            : ContextTargets.GetValueOrDefault(GetOperationName(apiPath)) ?? [];

    /// <summary>
    /// Extracts the operation name (the final path segment) from an API path, canonicalizing it the
    /// same way the transport layer (<see cref="System.Uri"/>) will when the request is built. The
    /// gate must classify against that canonical form: a destructive op disguised with a backslash
    /// (<c>Admin\DeleteTitle</c>) or a percent-encoded character (<c>Admin/%44eleteTitle</c>) is
    /// normalized to the real path on the wire, so without this it could slip past <c>--confirm</c>.
    /// Resolving the path against a base URI decodes percent-encoding, folds
    /// backslashes to '/', and drops any query/fragment in one step. The read-only check uses it
    /// too, so a query or fragment can't make a write look like a read.
    /// For example, "/Admin/DeleteTitle" yields "DeleteTitle".
    /// </summary>
    internal static string GetOperationName(string apiPath)
    {
        var relative = apiPath.Trim().Replace('\\', '/').TrimStart('/');
        var path = Uri.TryCreate(NormalizationBase, relative, out var resolved)
            ? resolved.AbsolutePath
            : relative;

        path = path.Trim('/');
        var lastSlash = path.LastIndexOf('/');
        return lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
    }
}

/// <summary>
/// The context value a destructive operation acts on directly, as the option that names it.
/// </summary>
/// <param name="Option">The option naming the target, such as <c>--playfab-title-id</c>.</param>
/// <param name="Mode">
/// What makes the context value the operation's target, for an operation that acts on it only in
/// one mode: a flag, such as <c>--overwrite</c> for <c>/Admin/UpdatePolicy</c>, or an option and
/// its value, such as <c>--entity title</c> for <c>/File/DeleteFiles</c>, or <c>--player</c>, given a
/// player that has to be looked up in the title; <c>null</c> when it always does. The target is
/// refused only from a command that takes the option and was given it.
/// </param>
internal sealed record ContextTarget(string Option, string? Mode = null);
