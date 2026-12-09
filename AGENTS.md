# Agent instructions for the XBOX CLI

This repository holds the source of the XBOX CLI (`xbox`), a .NET 10 command-line tool for building,
releasing, and operating games on XBOX. It signs in with Microsoft Entra ID and calls
PlayFab and Partner Center services. By default, commands show output designed for people;
`--output json` and `--output json-compact` write machine-readable JSON.

## Names and brand

- Call the product the **XBOX CLI**. Don't call it "XBOX Developer CLI", "XBOX Dev CLI", or
  "XboxDevCLI" in prose. The WinGet package ID, `XBOX.cli`, is an
  identifier and keeps its name.
- Write the brand as **XBOX** in prose, never "Xbox".
- Call XBOX's online services **XBOX services**, as in "XBOX services configuration," not
  "XBOX Live", except in a literal name such as Partner Center's **Xbox Live configuration** page.
- Keep identifiers exactly as they are: the `xbox` command, `XboxDevCLI` in namespaces
  and paths, repository names, `go.xbox/cli` links, configuration keys, and generated
  PlayFab source. New URLs and repository names use lowercase kebab case.

## Public-facing language

- Describe supported behavior, not internal implementation. Don't name internal
  services such as `XboxPartner` or expose internal routes in public documentation,
  CLI Help, errors, warnings, or progress messages.
- A replacement service name is usually unnecessary. Prefer wording such as
  "The request was rejected" or "The request timed out." Use "the service" when
  a noun is needed. Don't substitute "Partner Center" unless that attribution
  is verified.
- Preserve what failed, relevant status codes, and actionable troubleshooting
  guidance. Removing internal terminology must not make a message less useful.
- Preserve exact configuration keys and environment variables that users need
  to set, such as `XboxPartner:BaseUrl`. This isn't a request to rename code
  identifiers, configuration settings, or actual request routes.
- Help documentation links must point to relevant public documentation, not
  internal API routes. Omit the link when no suitable documentation exists.
- Write for a reader who has only this repository. Leave out how a decision was reached,
  who asked for it, "as discussed", and private issue or pull request numbers; say what
  is, and why when the reason changes what the reader does. Explain or replace jargon and
  abbreviations an outside developer wouldn't know, and don't link to anything they can't
  open.
- A code comment explains the code in terms of the code, the product, or a public spec,
  not an internal incident, conversation, or system.
- Help, output, prompts, errors, the skill, and the docs say how the CLI works, not how to
  behave. Don't tell the reader or their agent to keep something secret, be careful, or get
  approval; write the fact that makes the risk clear, such as "LogDownloadUrl is a
  pre-authenticated URL that grants access to the logs." Saying how to use the CLI, such
  as the command that fixes an error, is fine. This holds when an issue or a reviewer asks
  for a warning.

## Production safety

Agents working here run `xbox` against production titles and sellers with the user's
admin rights, and nothing on the server side stops a mistake. Before you run `xbox`, run
`xbox --skill` and follow it.

- Only PlayFab operations whose name starts with `Get`, `List`, or `Search` are
  read-only. Treat every other operation, and every `xbox` command that creates, changes,
  or deletes something, as a production change.
- Before a production change, show the user the command and say in one sentence what it
  changes and on which title or seller, including whether that target comes from saved
  context. Run it only after they say yes; a yes covers only the calls you showed. Ask
  before `xbox pc sandbox set` and `xbox pc sandbox launch-apps` too.
- `--confirm` is a backstop for scripts and accidents, not approval. Passing it yourself
  doesn't stand in for asking.

## Keep changes simple

Make the smallest change that does the job. Every line has to be read, tested, and
maintained.

- Handle a case only when something realistic triggers it. Don't add code for a service
  breaking its own response contract, a limit no game reaches, or a file layout this
  repository doesn't use. Unexpected input can fail with a plain error.
- Don't add validation, retries, fallbacks, options, settings, or abstractions before
  something needs them.
- Test the behavior the change adds, not libraries or behavior it didn't touch. Two or
  three cases usually show a behavior.
- Before acting on a review finding, check that it names a realistic trigger and what goes
  wrong for the user. If it doesn't, reply with why instead of adding code.
- Never simplify away a safety check, such as confirmation for destructive operations.

## Layout

| Path | Holds |
|------|-------|
| `src/XboxDevCLI/` | The CLI |
| `tests/` | Unit tests, property-based fuzz tests, and opt-in end-to-end tests |
| `tools/` | Generators for the PlayFab models and the Unicode width table |
| `docs/` | Docs for people using the CLI, with `contributing/` for contributors |

## Build and test

- The CLI targets **.NET 10**. `Directory.Build.props` sets `Nullable=enable`,
  `ImplicitUsings=enable`, and `TreatWarningsAsErrors=true`, so builds have zero warnings.
- Validate product changes with `dotnet build`, then `dotnet test`. Unit tests are xUnit,
  in `tests/XboxDevCLI.UnitTest/`.
- Tests that redirect `Console.Out` or `Console.Error` join
  `[Collection("ConsoleRedirect")]`, because console streams are process-global.
- The end-to-end (E2E) harness in `tests/XboxDevCLI.EndToEndTests/` runs offline checks during ordinary
  test runs; live tests skip unless `E2E_GITHUB_ENVIRONMENT` is set. See
  [Testing and coverage](docs/contributing/testing.md#live-end-to-end-tests)
  before opting in to real services.
- The end-to-end tests in `tests/XboxDevCLI.E2ETest/` run the CLI against production as the
  signed-in account, so they must leave nothing behind. Without `[LiveWriteFact]`, a test may run
  only:
  - commands that read;
  - `xbl config save --validate-only` of documents just downloaded and unchanged, or of a document
    that can't be parsed, which XBOX services answer before storing anything (they store changed
    documents to validate them);
  - `xbl config publish --validate-only` of a sandbox to itself, for a game with XBOX services, or
    of the account (any other validate-only publish writes);
  - writes the service refuses, as long as the write would change nothing even if the refusal
    failed.

  Mark a test that sends any other write `[LiveWriteFact]`, which runs it only with
  `XBOXDEVCLI_E2E_WRITE=true`. Never create anything that can't be deleted, such as a game,
  sandbox, or test account, never publish a playtest, and never let a test bind or unbind a game
  for real. Publish configuration only as `ConfigPublish_OfAnUnchangedSandbox_PublishesNothing`
  does: to a sandbox nobody else publishes to, only after its last publish succeeded and a
  validation right before shows nothing changed, and fail as soon as a publish starts a job. The
  checks narrow the risk to another publish landing between the validation and the publish; they
  don't rule it out. That test relies on nothing else changing the XBOX services configuration of
  the game the tests use, so the game needs to be one nobody changes by hand. The test files are
  the record of what runs, so `Cli.cs` has no allowlist of commands: don't add one or any other
  guard, and don't ask for one in a review. See
  [Testing and coverage](docs/contributing/testing.md#end-to-end-tests-with-your-own-account).
- Measure coverage with
  `dotnet test --collect:"XPlat Code Coverage" --settings coverage.runsettings`. Checked-in
  generated sources are excluded. Changes keep overall line coverage at or above **70%**,
  and coverage of changed lines at or above **80%**.
- Releases are single-file executables, so use `AppContext.BaseDirectory`, never
  `Assembly.Location`, which is empty there and fails the publish with IL3000.
- `NOTICE.md` lists every package the CLI ships, with its version, license, and copyright.
  Update it whenever a package is added, removed, or updated, including a transitive one; a
  unit test fails until it matches the build.

## Architecture

- `src/XboxDevCLI/Program.cs` composes the root command and owns configuration layering,
  shared API invocation, output formatting, and destructive confirmation.
- Top-level command factories live in `src/XboxDevCLI/Commands/` and are wired in
  `Program.BuildRootCommand`. PlayFab command families live in
  `src/XboxDevCLI/PlayFab/Commands/` and are wired through `PlayFabCommandFactory`.
- Add a command to the nearest command-family factory rather than growing `Program.cs`.
- Give every leaf command at least one Help example in `CommandMetadata.Examples`; a unit
  test fails for a command without one, and another checks that each example parses to its
  own command.
- Route PlayFab calls through `Program.InvokeApiAsync` or the shared command invoker,
  never an ad hoc `PlayFabApiClient` path. The shared route owns configuration,
  authentication, output, and destructive confirmation.
- Every PlayFab path must exist in
  `src/XboxDevCLI/PlayFab/Generated/PlayFabApiMetadata.cs`. Verify the exact path, request
  type, and response type; never invent an endpoint or infer a capability.
- Ship the read path (`Get`, `List`, `Search`) before anything that changes production.
- `Delete*` and `Shutdown*` operations, and the few others `DestructiveOperations` names, such as
  `UntagContainerImage`, require `--confirm` (`--yes`, `-y`) and fail closed
  in `PlayFabApiClient.CallApiAsync`, which throws `DestructiveOperationNotConfirmedException`
  unless `confirmedDestructive: true` reaches it. Every destructive call path must thread
  confirmation through. `ContextResolver` also refuses an operation whose direct target is
  a context value it filled in; today that's `/Admin/DeleteTitle` and
  `api-policy set --overwrite`, both on the title.
- Every command honors `--output` (`-o`): `terminal`, the default, shows the command's
  declared terminal view; `json` and `json-compact` write the response, and honor
  `--data-only`; `table` shows its declared table view. The default is `terminal` even when
  stdout is redirected. Results go to stdout; steps, progress, prompts, warnings, and
  failures go to stderr. A failure is written as rows, except that with `json` or
  `json-compact`, a failure with a JSON form, such as a service's error response, is written
  as that JSON document.
- Show progress for a long operation with `ProgressLine` in `src/XboxDevCLI/Output/`, which
  draws on stderr only when it's a terminal, and erases itself when disposed. A command that
  reads every page of a list uses `ListProgress`.
  A command that waits on a request with no partial results uses `RequestProgress`.
- Ask questions only through `TerminalPrompt` in `src/XboxDevCLI/Presentation/`, from the
  command's dependencies. It asks only when stdin and stderr are a terminal and `--no-input`
  isn't set; `Program.Prepare` reads `--no-input` before the command runs, so every prompt
  honors it. Check its `IsInteractive` before asking, and when it's false, fail and name the
  option that supplies the answer, such as `--confirm`. It draws each question as a step row.
  On Ctrl+C, a prompt ends its line and throws.
- Ctrl+C cancels the `CancellationToken` System.CommandLine passes to the action; pass it to
  every wait, and don't add signal handlers or `Environment.Exit`, except a handler that only
  restores the terminal, as `Presentation/LogoAnimation.cs` does. Let the caller's
  cancellation reach `CommandErrorBoundary`, which exits 130 and writes nothing, and tell it
  apart from a timeout with `when (!cancellationToken.IsCancellationRequested)`. Say nothing
  changed only when the request wasn't sent; after it might have been, never resubmit, and
  print a read-only check and the correlation ID. Don't change a command's documented exit codes,
  listed in [Exit codes](docs/commands.md#exit-codes) and
  [Safety](docs/safety.md#an-interrupted-write-reports-that-its-outcome-is-unknown), as a
  side effect of other work. Before 1.0, a needed change can be made on purpose, with its Help,
  docs, and tests.
  `CtrlCConsistencyTests` and `TerminalPromptTests` show the tests to add.
- Static offline data belongs in `src/XboxDevCLI/Resources/` as an `EmbeddedResource`.

### Terminal output

The terminal format is designed for each command, in one visual style: rows of a status
glyph, a dim label, a value, and a dim detail, such as
`✓ Readiness   Passed   Embargo date OK  [1s]`. The framework is in
`src/XboxDevCLI/Terminal/`, and only that folder uses Spectre.Console; a test fails if any
other file does.

- Every leaf command declares `Terminal` in its `CommandMetadata`; a unit test fails for one
  that doesn't. Use `TerminalView.Collection` or `TerminalView.List` for a list,
  `TerminalView.Record` or `TerminalView.Rows` for one record, `TerminalView.Outcome` for a
  change, and `TerminalView.Rendered` for a command that draws its own steps with `StepLog`.
- Choose the few fields a reader needs, as for a table view, and write their paths with
  `nameof`. Set `Redact: true` on a credential.
- Name styles by purpose with `StyleNames`, never by color, and build text with `Line`, which
  removes control characters from service data. Never build Spectre.Console markup.
- Write a result through `ResultWriter`, so the format is chosen in one place, and a failure
  through `ErrorWriter`, which writes rows, or the failure's JSON document for JSON output. A
  new kind of failure with a JSON form builds it in one function and writes it with
  `ErrorWriter.TryWriteJson`; a command never checks the format to choose how to write an
  error. A command with steps writes them with `StepLog` on stderr, confirms with
  `StepLog.ConfirmAsync` and its bound `TerminalPrompt`, and writes its result with
  `ResultWriter.WriteAfterSteps`.
- A test reads JSON only with `--output json` or `--output json-compact`, and checks a
  terminal view at a fixed width with `TerminalStream.Simulate`.

### Table output

`--output table` is opt-in: a command declares a `TableView` in its `CommandMetadata`, and
commands without one refuse `table` rather than quietly returning another format. When adding
a command that returns a list or a single record, decide whether it deserves a view, and if
so:

- Write column and collection names as `nameof(SomeResponse.SomeField)`, never string
  literals. The generated models name properties exactly as the wire does, so `nameof`
  produces the right string and a swagger regeneration that renames the field breaks the
  build instead of rendering a column of dashes.
- Pick a handful of columns a reader wants at a glance, not every scalar on the model — a
  row has to fit a terminal, and inferring columns is what makes `az ... --output table`
  lossy. Columns must name scalar fields; use a dotted path to reach inside a nested
  object, or a `Transform` to reduce a list to a scalar, such as a count. When each record
  holds a list of the records worth showing, such as roles holding members, set the view's
  `Expand`; when they're split across several lists, use `TableView.Merged`, and set
  `OnlyIn` on a column that only some of those lists have.
- Set `Redact: true` on any column holding a credential. Tables end up in screenshots and
  scrollback; JSON still returns the real value.
- If the command formats its own response rather than using the shared invoke path, it
  must consult `OutputOptions.TableView`. Declaring a view and then formatting JSON
  anyway has shipped once and is invisible to tests that check the renderer and the
  declaration separately.

A validating test walks every declared view against its generated response model and
fails the build on a field that doesn't exist, a non-scalar column, or an unredacted
credential. The command's page under `docs/commands/` says whether it accepts `--output
table`, and must be updated in the same change.

## Documentation

The `docs/` directory is plain Markdown that ships with the source; there is no site
generator. A unit test checks that every `xbox` command and option the docs name exists,
but nothing checks that every command is documented, or that the docs describe it
correctly. Every command, verb, or option change must update them in the same pull request.

`docs/known-issues.md` lists the known problems and unfinished features in the latest
release. A change that ships one adds an entry, and a change that fixes one marks its entry
**Fixed** rather than deleting it; see
[Editing the docs](docs/contributing/documentation.md#known-issues).

The command reference follows the command tree. `docs/commands.md` covers `xbox` itself;
`xbox <command>` is documented in `docs/commands/<command>.md` (for example
`docs/commands/xbl.md`), and `xbox playfab <service>` in
`docs/commands/playfab/<service>.md` (for example `docs/commands/playfab/mps.md`). Add your
command to the page for the group it belongs to. A new group needs its own page in the
matching place, a row in its parent page's command table, and an entry in the tree in
`docs/README.md`.

Keep the source portable, because it is intended for publication elsewhere: link between
pages with relative file paths (`[Commands](commands.md)`), never absolute URLs or
site-generator template syntax. Front matter carries `title` and a one-sentence
`description`, and nothing else, and the page's `#` heading matches its `title`.

Follow the existing command table, option table, and runnable-example shape, and explain
non-obvious requirements and conflicts. Include an API path column only for public APIs that
readers can call, such as PlayFab, never for internal service routes. Extend an option table
(and add a subsection when needed) for a new option. Say on the command's page whether it
accepts `--output table`. Changes to destructive behavior or confirmation must also update
`docs/safety.md`.

Say only what the reader needs to understand, decide, act, avoid a risk, or verify the
result. Accurate isn't the same as needed.

- Describe what the reader sees and does, not how the CLI does it.
- Document a case only when a realistic reader will meet it.
- Say what a command doesn't do only when a reader would expect it to.
- Explain why only when the reason changes what the reader does.
- Don't restate in words what an option's name, an example, or a command's output already
  shows, and don't tell readers how to write their scripts. Give the facts a script depends
  on, such as exit codes and which output can change between releases.
- Keep tutorials on the common path, and put exceptions on the reference page.
- Make every code block work when pasted whole. Put alternatives, and examples that change
  something, in separate blocks; a list of read-only examples can share one.
- Say each shared fact once, on the page that owns it, and link to it there. For example,
  `docs/commands/context.md` owns where a command gets its seller or title.
- Warn only when a command does something its name doesn't tell the reader, such as removing
  what you didn't name, making a change you can't reverse, or reaching players or
  certification. Don't warn that a command which changes something changes it.

Help and the docs are read on every platform, so examples must work in PowerShell and in a
POSIX shell:

- Write a relative path with `/`, such as `save.json` or `xbox-config/save.json`, or as
  `./name` when it needs a prefix. Never use `\`.
- Write an absolute path in sample output as `<path>` in Help, and under `D:\NodArena\`, such
  as `D:\NodArena\save.json`, in the docs.
- Keep a command on one line. Don't continue lines with `\` or a backtick.
- When a step needs syntax for one shell, such as setting an environment variable, give an
  "In bash or zsh:" block followed by an "In PowerShell:" block.
- In the docs, pass a JSON request body by piping it, as in
  `echo '{"Keys":["MyKey"]}' | xbox playfab api /Admin/GetTitleData --body-file -`, rather than
  inline with `--body`, which Windows PowerShell 5.1 breaks. Keep the piped JSON free of
  backslashes, which `echo` in zsh and some other shells interprets; if the body needs one,
  save it to a file and pass `--body-file <file>`. When the command can't read stdin,
  say what to use instead. Link to
  [Windows PowerShell 5.1](docs/playfab-api.md#windows-powershell-51) rather than
  repeating the explanation.
- Steps for one platform, such as installing on Windows, use that platform's paths and shell.

Write for developers who are comfortable with a terminal, and define XBOX, Partner Center,
and PlayFab concepts on first use. Address the reader as *you*, in the present tense and
active voice, with contractions such as *can't* and *don't*. Use *must* for a requirement,
*should* for a recommendation, *can* for a capability, and *might* for a possibility, rather
than *may*. Write *sign in*, not *log in*, except in literal names such as `xbox auth login`.
Leave out *simply*, *just*, and *easy*. Expand product and domain acronyms such as SCID and
GDK on first use in a page. Keep headings sentence case and unique at each level, write link
text that names its destination rather than a raw URL, and start bullets with hyphens.

## Example data

Docs, Help examples, and test fixtures are published, so they use fictitious names and
placeholder identifiers, never values copied from a real title, account, or response.

- **Companies:** Nod Publishers (`nodpublishers.com`), and Lucerne Publishing
  (`lucernepublishing.com`) when a second is needed. Both are cleared for use as
  fictitious names. Don't use Contoso, Fabrikam, real studios, or real game names.
- **Games:** names under those companies, such as `Nod Arena`, `Nod Rally`, and
  `Lucerne Rally`, with package names such as `Nod.Arena_abc123` and the publisher
  `CN=Nod Publishers`.
- **People and hosts:** `dev@nodpublishers.com`; storage hosts such as
  `nodpublishers.blob.core.windows.net`.
- **Identifiers:** reuse the placeholders already in the repository, in the right format:

  | Identifier | Placeholder |
  |---|---|
  | PlayFab title ID | `ABC123` |
  | PlayFab player ID (master player account) | `PLAYER123` |
  | PlayFab title player account ID | `TITLEPLAYER123` |
  | PlayFab GUID ID, such as a build, session, experiment, or catalog item ID | `11111111-2222-3333-4444-555555555555`, counting up (`22222222-3333-4444-5555-666666666666`) when an example needs more than one |
  | Economy operation token | `OPERATIONTOKEN123` |
  | Seller ID | `1234567`, or `<SELLER_ID>` where the reader saves their own seller |
  | Playtest audience ID | `11111111-2222-3333-4444-555555555555` |
  | XBOX title ID | `1234ABCD` |
  | SCID | `aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee` |
  | Store ID | `9N0000000000` |
  | Product ID | `00000000000000000042` |
  | Microsoft account (MSA) app ID | `0000000040ABCDEF` |
  | XBOX user ID (XUID) | `2533274900000001` |
  | PlayStation Network (PSN) account ID | `1000000000000000001` |
  | SteamID | `76561190000000001` |
  | Nintendo Service Account ID | `0123456789abcdef` |
  | Sandbox | `XDKS.1`, `ABCDEF.1`, `TESTSB.42`, or `RETAIL` |

Readers copy examples, so an example that only reads leaves out `--seller-id` and uses the
seller the reader saved. An example that changes something passes `--seller-id 1234567`, so it
names its target.

Keep a placeholder's format, length, and casing when it matters to the test, such as a
display width or a case-sensitive sandbox name.
