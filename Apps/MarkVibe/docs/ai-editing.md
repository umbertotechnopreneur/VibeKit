> **File name** `ai-editing.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\ai-editing.md`<br>
> **Path relative to the MarkVibe application root** `docs/ai-editing.md`

<!-- VBWR B

  Project: MarkVibe
  Repository: https://github.com/umbertotechnopreneur/MarkVibe
  Creator: Umberto Giacobbi | https://umbertogiacobbi.biz

  VibeWare: Human intent, AI execution, and plenty of tokens
  Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto

  Created with AI: OpenAI Codex; Markdown AI contract and validation scope; 2026-10-11
  Human guidance: Umberto Giacobbi; scoped edits, semantic costs and a one-minute deadline
  Modified with AI: OpenAI Codex; native conversation, request context and API key setup dialog; 2026-12-04
  Human guidance: Umberto Giacobbi; proposal 07 and replay of fifteen full exchanges
  AI disclosure: AI-DEVELOPMENT-DISCLOSURE.md

  Copyright (c) 2026 Umberto Giacobbi
  License: MIT (see LICENSE)

VBWR E -->

# Markdown AI editing

The assistant can explain its own capabilities and workflow when asked, for
example, "What can I do?". These answers are displayed as reviews in the user's
language and never replace the document. Guidance covers opening a document,
optional selection, example editing requests, explicitly selected read-only
references with token estimates, reviewing and applying a proposed edit, Undo and
saving copies.

Use **AI** beside the view controls. If the assistant needs an API key, select
**Enter API key** to open the verification dialog. Choose **OpenAI** or
**OpenRouter**, paste the key into the masked field and select **Verify and
connect**. A successful verification saves the key. The dialog shows a large,
centered confirmation with **Verification details** initially collapsed. Select
**Close** to return to the assistant, which selects the verified provider and
refreshes its available models. Settings also lets you manage the connections
and select **Codex CLI**.

The right pane keeps the message field at the bottom of the conversation. The
context controls show the current editing target, reference documents, model,
reasoning level and estimated input for the next message. Press Enter to send or
Shift+Enter to insert a line break.

## Choose and test a connection

**OpenAI API key** is the default and works in the Windows desktop.
Verification sends one short diagnostic prompt to the Responses API using
`gpt-4.1-mini`. The request sends no document content, sets `store: false`, and
can consume a small amount of API usage. A completed, nonempty reply validates
generation for the test model. In Settings, **Test OpenAI key** shows the
assistant's reply or a connection error. Leaving that field empty tests the saved
key. A failed or cancelled test keeps the previous key.

**OpenRouter** uses a separate key entered in the masked **OpenRouter API key**
field. **Verify OpenRouter key** checks the supplied credential with OpenRouter
and saves it locally on success. Verifying a stored key from an empty field tests
its current authorization. The check sends the credential to OpenRouter's key
endpoint. Model choices come from the compatible models listed for that account,
and usage and billing follow OpenRouter.

In Settings, if the currently selected API provider has no saved key,
successfully verifying a new key for the other API provider selects that provider
for the conversation. The AI provider setting also lets you choose which
verified connection to use.

**Codex CLI** uses the installed Windows `codex` executable and its existing login.
MarkVibe does not install it, sign in for you or copy its credentials. The CLI
Test button makes a short synthetic request and checks its reply; it does not
send the open document or references. It can consume the CLI account's usage.
The resulting modal explicitly reports **Test passed** or **Test failed**.
Closing Settings cancels the test and suppresses delayed result dialogs.

Each send uses the selected provider. CLI authentication, model availability and
usage follow the CLI account. The retained model catalog describes supported
choices, and a successful request confirms CLI access. Preflight uses estimates
for Codex CLI and OpenRouter.

The integration follows OpenAI's [non-interactive CLI documentation](https://learn.chatgpt.com/docs/non-interactive-mode)
and [authentication guidance](https://learn.chatgpt.com/docs/auth). A locally
present login is status information, not a passed remote connection test.

Select document text before moving focus to the prompt to edit that selection.
The managed request captures the selection and document fingerprint before sending.
Reader text is mapped only where an exact literal source span exists. Unsupported or partially overlapping selections disable submission
and direct the user to Source; they never silently become whole-document edits.
Monaco and the plain-source fallback map raw UTF-16 offsets, including CRLF and
mixed line endings. Generated diagram/image text is not a Markdown source range.

## Conversation and edit proposals

A new conversation shows a welcome bubble and four example requests. Choosing an
example fills the message field for editing before sending.

MarkVibe keeps the conversation in memory for the active document and provider.
Each send includes up to 15 completed exchanges in chronological order, with the
full text of each user message and assistant reply. A sixteenth completed
exchange removes the oldest from the conversation. Only a complete response
adds an exchange. **New conversation** clears the conversation and its pending
proposal. Switching documents or providers starts a fresh conversation. Applying
a proposal to the active document keeps the conversation open.

```mermaid
sequenceDiagram
    accTitle: Markdown chat request and proposal approval
    accDescr: MarkVibe sends local conversation history with the current editing target. A complete reply enters history. Only an approved proposal may replace its captured revision.
    actor User
    participant Panel as Assistant and local conversation
    participant Model as Workspace model
    participant Provider as Selected provider

    User->>Panel: Send a message
    Panel->>Model: Capture document or selection and current revision
    Model-->>Panel: Return target source and selected read-only references
    Panel->>Provider: Send system messages, up to 15 exchanges, current context and new message
    Provider-->>Panel: Return structured reply
    alt Complete edit proposal
        Panel-->>User: Add exchange and show proposal
        opt User applies while the captured revision is current
            User->>Panel: Apply changes
            Panel->>Model: Replace captured range or document
            Model-->>Panel: Publish the new managed draft
        end
    else Complete review
        Panel-->>User: Add exchange and display review
    else Cancelled, invalid or obsolete
        Panel-->>User: Show the outcome
    end
```

The two system messages explain MarkVibe's workflow and limit the assistant to
text-only Markdown editing, review and product help. Each request carries the
completed exchanges, the current editing instruction, the current document or
selection, and the explicitly selected read-only references. The current source
is the sole editing target. Historical proposals and reference material provide
context. The history carries the previous messages and replies, including any
reference excerpts they contain.

The **AI collection** belongs to the current workspace and retains up to 16
canonical Markdown paths. Add/remove documents from the map or AI panel, or clear
the collection. The panel shows a local estimate before sending; incomplete
metadata is shown as pending rather than as a zero-cost reference. These estimates
make no API calls. On send, source comes from the current managed revision, with
at most 1 MiB UTF-8 per reference and 4 MiB combined. The open editing target is
excluded from the reference payload and reference-token total. References provide
context only: an edit can replace the captured open document or selection, never
another collected document.

Responses use a strict JSON schema with `kind`, `markdown` and `summary`. A complete
`edit` is parsed and offered as a proposal. **Apply changes** updates the captured
document or selection only while its revision is current. A complete `review`
appears in the conversation. Proposed and applied Markdown uses the existing
managed parser and renderer sanitizer. Refused, truncated, malformed, obsolete or
cancelled responses cannot replace source.

The OpenAI Responses API receives the full history as ordered user and assistant
messages on every send. The request grants no tools, sets `tool_choice: none` and
`store: false`, and selects Standard service. MarkVibe owns the conversation state
and makes standalone requests. [OpenAI structured outputs](https://developers.openai.com/api/docs/guides/structured-outputs)

OpenRouter receives the same request context through its Responses endpoint
using the OpenRouter model selected for the request. Its structured reply uses
the same proposal and review contract. [OpenRouter Responses API](https://openrouter.ai/docs/api/api-reference/responses/create-responses)

Codex CLI receives the same exchanges, target, references and current instruction
through standard input. Each request runs in a temporary working directory with
an ephemeral read-only session and its own system instructions. MarkVibe configures
the invocation without loading the user's tools or plugins. The CLI's structured
final reply uses the same managed result contract. Cancellation or expiration of
the deadline terminates its process tree. The CLI's read-only sandbox allows
filesystem reads.

### Native assistant controls

`WindowsAiPanel` renders the managed `WindowsAiSession` snapshot with WinUI
controls. The pane presents the transcript, composer, context, progress,
cancellation and proposal actions. `WindowsAiSession` owns the conversation,
request state and revision checks. Markdown selection reaches the session as
source coordinates. The desktop model persists pane geometry.

### Deadline and cancellation

An AI send has a **60-second deadline** that covers preparation, counting and
generation. Cancellation propagates into native HTTPS or the CLI invocation.
Late replies from cancelled or superseded requests cannot enter the conversation
or become a proposal. MarkVibe leaves retries to the user.

## Catalog, cost and context

The embedded [model snapshot](../src/MarkVibe.Core/AI/openai-models.json) retains
the retrieval timestamp, sources, Standard text prices, long-context multipliers,
supported reasoning levels, full context, maximum input and maximum output.
For OpenAI, account availability comes from `GET /v1/models`. Refresh the
embedded catalog's public facts with:

```powershell
node scripts/update-openai-models.mjs
```

The downloader uses only official public Markdown documentation, no credential
or private files. It replaces JSON only after all downloads and required fields
succeed. Pricing is a dated snapshot and may change, including promotional rates.
The app does not silently download catalog changes during a request.

OpenAI model badges show **Cheap** in green, **Affordable** in amber, and
**Prohibitive** in red. These are relative Standard output-price categories for
models priced up to 5 USD per million output tokens, up to 20, and above 20
respectively. The documented long-input multiplier can change the badge. Actual
usage depends on input, output, reasoning and caching. [Official OpenAI pricing](https://developers.openai.com/api/docs/pricing)

The seven retained models currently document 1,050,000 context tokens, at most
922,000 input tokens and 128,000 output tokens. MarkVibe reserves the documented
maximum output for response plus reasoning and uses the remaining full input
capacity. It does not shrink context to a small conversational budget. The app's
existing **1 MiB document**, block/headings and **16,000-character prompt** limits
still apply independently. [GPT-6.1 Sol limits](https://developers.openai.com/api/docs/models/gpt-6.1-sol).

Preflight includes system/schema, the full conversation, the current document or
selection, the references and the new message in the model limit. OpenAI preflight
counts the actual input. For the other providers, or when the OpenAI count is
unavailable, a conservative UTF-8 byte bound controls admission. When the input
does not fit, MarkVibe blocks the send
and keeps the completed exchanges. Reduce the current Markdown context, shorten
the new message or choose **New conversation** to continue.

The next-request context estimate includes the conversation history and the
current input. Usage from the last response is reported separately from that
estimate. Provider totals show input and output where available. Reasoning is
part of output, and cached tokens are part of input. [OpenAI token counting](https://developers.openai.com/api/docs/guides/token-counting)

## Local drafts and original files

Approved edits replace the in-memory document and update its reader, source,
headings, title/path search and map metadata. Local Undo/Redo requires no API
call. The next send uses the current effective Markdown. Revision/session checks
prevent an old proposal from modifying a different revision or page. Active
graph-card gestures prevent a commit. Document renderer input freezes briefly
during the managed replacement.

**Save Markdown copy** opens a native destination. The picker prevents
replacement of the current original file. **Restore original**
discards local Markdown edits after confirmation. Closing or replacing a workspace
protects unsaved drafts and requests. Draft sessions are limited to sixteen pages;
restored or explicitly saved sessions can expire without discarding unsaved source.
Original files and annotation sidecars are not silently rewritten by an AI reply.

> **File name** `ai-editing.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\ai-editing.md`<br>
> **Path relative to the MarkVibe application root** `docs/ai-editing.md`
