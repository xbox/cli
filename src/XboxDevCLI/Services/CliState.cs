// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace XboxDevCLI.Services;

internal static class CliState
{
    /// <summary>Locates the state folder. Tests point it at a folder of their own.</summary>
    internal static Func<string> Locate { get; set; } = GetUserDirectory;

    internal static string GetDefaultDirectory() => Locate();

    // On Unix, the default option returns an empty string when the folder doesn't exist yet,
    // which would put state, including the token cache, in the current directory.
    internal static string GetUserDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify),
            "XboxDevCLI");
}
