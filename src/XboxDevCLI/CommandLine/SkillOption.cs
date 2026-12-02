// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// <c>--skill</c> prints the agent skill built into the CLI, <c>Resources/SKILL.md</c>. Like
/// <c>--help</c> and <c>--version</c>, it describes the CLI itself, here to an AI agent, which
/// reads it from the CLI it's about to run, so the skill always matches that version.
/// </summary>
internal sealed class SkillOption : Option<bool>
{
    internal const string ResourceName = "XboxDevCLI.Resources.SKILL.md";

    public SkillOption()
        : base("--skill")
    {
        Description = "Print the agent skill that teaches AI agents to use the CLI.";
        Arity = ArgumentArity.Zero;
        Action = new SkillAction();
    }

    internal static string Read()
    {
        using var stream = typeof(SkillOption).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The built-in skill '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal sealed class SkillAction : SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            ArgumentNullException.ThrowIfNull(parseResult);
            parseResult.InvocationConfiguration.Output.Write(Read());
            return 0;
        }
    }
}
