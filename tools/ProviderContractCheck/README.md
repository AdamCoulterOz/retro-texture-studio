# ProviderContractCheck

**Status: UNRUN.** Nobody has compiled or run this yet. The supervisor will run it offline on .NET 10.0.403.
Every outcome below is a **hand-derived prediction** made by reading the source. None of it has been observed.

**What this is:** an offline regression harness for the **actual** `OpenAiImageClient` and `GeminiImageClient`
(`src/TextureStudio.Core/Generation/`). The precreated csproj links every Core source file. Each client gets an
`HttpClient` whose only handler is an in-memory fake. The harness checks the outbound request, response parsing,
cancellation, error messages, response disposal and the HTTP status carried on the thrown exception.

**What this is not:** it is not evidence about provider network/API behaviour, accepted parameters, rate limits
or billing. All bodies are synthetic and nothing in it implies a provider answers that way. The App's
`StudioState` (including `IsTransientApiError` / `GenerateWithRetryAsync`) is **not** built or executed. The
harness does not retry, and it does not classify errors as retryable or not.

## Run

From the worktree root:

```sh
cd tools/ProviderContractCheck
dotnet run -c Release
echo "exit=$?"
```

Run it from this folder so that `global.json` and `NuGet.Config` apply. `NuGet.Config` clears every package
source. If restore asks for a package, or a linked Core file fails to build on net10, report that. Do not add a
source, package or stub, and do not retarget anything.

## No network, no real credentials

- `FakeHandler` derives from `HttpMessageHandler`, not `DelegatingHandler`. It has no inner handler, so it cannot
  forward anything.
- `Fake.NewClient(FakeHandler)` is the only place an `HttpClient` is constructed. No `HttpClientHandler`,
  `SocketsHttpHandler` or parameterless `HttpClient` appears anywhere in the harness.
- The real endpoint URLs appear only as strings that the captured request URIs are compared against.
- The preflight sends to `https://preflight.invalid/…`. `.invalid` is a reserved name, and the fake answers the
  request anyway.
- The keys are `FAKE-OPENAI-KEY-placeholder-not-a-credential` and `FAKE-GEMINI-KEY/placeholder+not=a&credential 0`.
  The Gemini key includes `/ + = &` and a space so that query escaping is actually tested.
- The harness reads no files, environment variables, keys or game data. `ListImageModelsAsync` and the
  ChatGPT-plan clients are compiled because all of Core is linked, but they are never called.

## Exit codes and output

| Exit | Meaning |
|---|---|
| 0 | Every check PASSed |
| 1 | At least one check FAILed. The diagnostic follows on the same line |
| 2 | Setup error: preflight failed, a `HarnessFault` was raised, or the harness itself threw |

Output lines:

- `PASS <label>: <detail>` or `FAIL <label>: <failure> | <failure> …`. One check can record several failed
  sub-assertions, and every one is listed.
- `SETUP <label>: …` reports a setup error.
- `INFO …` reports scope, timeouts and the observations that are not asserted (see "Disposal").
- `SUMMARY` lines give totals per group, per matrix column (`matrix */status-code` and so on) and overall.

Labels are slash paths, for example `openai/multipart/3-inputs-quality-high` or `matrix/gemini/403/status-code`.

## Bounded timeouts

Nothing in the harness can hang indefinitely:

- **Per check:** each check has a 20 s budget. The `Task.WhenAny` hang guard reports FAIL if a check exceeds it.
- **Cancellation while the handler awaits:** the handler must be entered within 5 s, and the call must complete
  within 5 s of `Cancel()`.
- **Handler hold:** the fake handler waits at most 10 s for cancellation. If it gets none, it throws
  `HandlerHoldExpired`.
- **No `HttpClient` timeout:** `HttpClient.Timeout` is infinite, as in the App. Any cancellation the harness sees
  therefore comes from the test's own token.

## Checks (81)

Request assertions run inside the fake handler, against the live request, before it responds. An in-handler
counter then confirms that the inspection actually ran. Every check that receives a response also asserts:

- exactly one fake send
- exactly one response produced
- the client disposed the `HttpResponseMessage` it received

### OpenAI (12)

- **`openai/prompt-only/json-quality-{null,empty-omitted,high}`:** checks the following:
  - `POST https://api.openai.com/v1/images/generations` with `Bearer <fake>`, and the key is not in the URL.
  - The body is `application/json; charset=utf-8`. Its property set is exactly `model,prompt,size`, plus
    `quality` only when quality is non-empty.
  - The prompt round-trips exactly. It contains quotes, non-ASCII characters, `<&>` and a newline.
  - `data[0].b64_json` decodes to the exact synthetic bytes. Those bytes include every value 0–255, so the
    base64 contains `+` and `/`.
- **`openai/multipart/{3-inputs-quality-high,2-inputs-quality-null}`:** checks the following:
  - `POST …/v1/images/edits` with `Bearer <fake>`, as `multipart/form-data` with a boundary.
  - The text fields `model, prompt, size [, quality]` each appear exactly once, with exact values and nothing
    extra.
  - There is one `image[]` part per input, `image/png`, with a filename. The parts are byte-exact and in input
    order.
  - On the serialized wire, the input byte sequences appear in order and the boundary delimiter is present.
  - The caller's input arrays are unchanged afterwards.
  - Text field order and the exact filenames are **not** asserted, because no repo contract states them.
- **`openai/no-image/{empty-data-array,empty-b64_json}`:** the client throws exactly `InvalidOperationException`
  with the message `OpenAI returned no image (<body>).`
- **`openai/cancel/before-send`:** see "Cancellation".
- **`openai/cancel/while-handler-awaits`:** see "Cancellation".
- **`openai/error-message/body-{300-unchanged,301-cut-to-300,1000-cut-to-300}`:** an HTTP 400 gives
  `HttpRequestException` with exactly `OpenAI API 400: ` + the first ≤300 body characters, with no suffix
  (`OpenAiImageClient.cs:70,83-84`). These checks test the message only.

### Gemini (21)

- **`gemini/request/*` (5):** checks the following:
  - The request is `POST https://generativelanguage.googleapis.com/v1beta/models/<model>:generateContent`.
  - The query has exactly one parameter, `key`, and it unescapes to the fake key.
  - The body is `application/json`, with top level `contents,generationConfig`.
  - `contents` has one element. Its `parts` are `{text: prompt}`, then one
    `{inline_data:{mime_type:"image/png",data}}` per input, byte-exact and in order.
  - `generationConfig` always holds `responseModalities: ["IMAGE"]`. The optional properties are checked as
    exact key sets:
    - `minimal-no-optional-config`: nothing optional.
    - `aspect-without-size-is-dropped`: an aspect ratio without a size yields no `imageConfig`.
    - `size-only`: `imageConfig` is exactly `{imageSize}`.
    - `full-config-3-inputs`: `imageConfig {aspectRatio,imageSize}`, `topP` 0.85 and
      `thinkingConfig {thinkingLevel}`.
    - `topP-zero-kept-whitespace-thinking-omitted`: `topP: 0` is kept, and a whitespace thinking level is
      dropped.
  - These expectations are written out by hand from `GeminiImageClient.cs:24-53`. They are not computed by
    reusing the client's own logic.
- **`gemini/response/*` (4):** the exact image bytes are returned from:
  - a `inlineData`/`mimeType` part
  - a `inline_data`/`mime_type` part (the two bodies differ only in those key names)
  - a text part that is followed by an image
  - an image in the second candidate, after a candidate that has no content
- **`gemini/diagnostic/*` (7):** each case throws exactly `InvalidOperationException` with this exact message
  (`GeminiImageClient.cs:66-110,125`):

  | Check | Message |
  |---|---|
  | block reason | `Gemini blocked the prompt: SYNTHETIC_BLOCK_REASON.` |
  | text-only with STOP | `… (model replied with text instead: "…").` |
  | finish reason only | `… (finish reason SYNTHETIC_FINISH_REASON).` |
  | finish reason + text | `…; model said: "…"` |
  | no candidates | `… (response: <body>).` |
  | STOP with empty parts | `… (response: <body>).` |
  | 450-char text | cut to 400 chars + `…` |

  The finish and block reasons are synthetic strings, not claims about real provider values.
- **`gemini/cancel/*` (2):** see "Cancellation".
- **`gemini/error-message/body-{400-unchanged,401-…,1000-…}`:** an HTTP 400 gives exactly `Gemini API 400: ` +
  the body cut to 400 characters, followed by U+2026 only when the body was cut. These checks test the message
  only.

### Cancellation (2 per client)

- **`before-send`:** the token is cancelled before the call. If the fake handler is reached, it would answer 200
  with a valid image. A client that dropped the token would therefore return bytes and FAIL. The check asserts:
  - an `OperationCanceledException` (or a subclass)
  - zero responses produced
  - at most one handler entry

  Whether `HttpClient` reaches the handler at all with an already-cancelled token is framework behaviour. The
  harness reports it (`entered Nx`) but does not assert it.
- **`while-handler-awaits`:** the fake signals entry, then waits for its token (bounded at 10 s). The test
  cancels only after it sees the entry. The check asserts:
  - `OperationCanceledException` within 5 s
  - the handler's own token observed the cancellation
  - exactly one send and zero responses

### Status matrix (48 = 8 rows × 2 clients × 3)

Rows:

- `400 "size 500x500 rejected"`
- `403 "UNAVAILABLE"`
- controls: `429`, `500`, `502`, `503`, `504` and `401`, each with the body `synthetic <code> control body`

Each row sends one prompt-only request to each client. The response is reported as three separate checks:

- **`…/status-code`:** `HttpRequestException.StatusCode == (HttpStatusCode)<code>`. **This is the required
  expectation. It is not weakened to match current behaviour.**
- **`…/message-intact`:** the message is exactly `OpenAI API <code>: <body>` or `Gemini API <code>: <body>`.
  The existing prefix is preserved, so this would also catch a fix that rewrites the message. Truncation at the
  limits is covered by the `error-message` checks.
- **`…/one-send-response-disposed`:** exactly one fake send (the harness never retries) and the response is
  disposed.

## Predicted defects vs observed results

**Observed results: none. The harness has not been run.**

**Predicted (hand-derived): 65 PASS, 16 FAIL, 0 SETUP, exit 1.**

- **Predicted defect, 16 FAILs:** all `matrix/*/*/status-code` checks. Both clients throw
  `new HttpRequestException(string)` (`OpenAiImageClient.cs:70`, `GeminiImageClient.cs:60`). That constructor
  leaves `StatusCode` null, so each check should print `expected 400 (BadRequest), got null` and so on.
  - The Core change this establishes is to pass the status when throwing, for example
    `new HttpRequestException(message, null, response.StatusCode)`, and keep the message text unchanged.
  - This harness does not make that change. It is outside the allowed scope.
- **Why status metadata matters (static reading only, not executed):** `StudioState.IsTransientApiError`
  (`StudioState.cs:4854-4860`) classifies errors by substrings of the message: `" 429"`, `" 500"`…`" 504"`,
  `RESOURCE_EXHAUSTED` and `UNAVAILABLE`.
  - The 400 row's message, `OpenAI API 400: size 500x500 rejected`, contains `" 500"`.
  - The 403 row's message contains `UNAVAILABLE`.
  - Read statically, both would be treated as transient and re-sent up to three times.
  - This is a prediction from reading code. The harness does not execute or reproduce the classifier, and it
    makes no claim about how often providers send such bodies.
- **Predicted PASS:** everything else. If any of those checks FAILs, the stated assumption is wrong for the
  current source. Report it, and do not edit the source or the expectations to make it pass.
- **Least certain predictions:** these depend on serializer and framework details rather than repo code:
  - `gemini/request/*` assumes `PostAsJsonAsync`'s web-default camelCase policy leaves `inline_data`,
    `mime_type`, `imageSize`, `thinkingLevel` and the other names as written.
  - `openai/prompt-only/*` assumes `StringContent(…, Encoding.UTF8, …)` reports charset `utf-8`.

## Disposal

- **Asserted:** the client disposes the `HttpResponseMessage` it receives. `TrackingResponse` overrides
  `Dispose(bool)`, and the preflight verifies that this tracking works. This follows from the clients' own
  `using var response`.
- **Observed only (`INFO`):**
  - **Response content:** whether the response *content* was disposed. That happens through
    `HttpResponseMessage.Dispose`, which is framework behaviour.
  - **Request content:** whether the *request* content is still readable after the call. `HttpRequestMessage`
    has no public disposed flag, so the probe relies on `ObjectDisposedException`.
  - **Predictions, unverified:**
    - OpenAI: disposed, because the client uses `using var request`.
    - Gemini: probably still readable, because `PostAsJsonAsync` builds the request internally and is not known
      to dispose it.

  Neither observation is asserted.

## Limits and unverified assumptions

- Linked Core is compiled for **net10.0**, but production targets **net11.0**. A PASS is evidence about the net10
  build of the same source.
- **Repo contracts:**
  - The hard-coded endpoint strings, message formats and truncation limits are taken from the current source. No
    separate written spec exists, so the source and its comments are the contract.
  - The `" 429"`/`" 5xx"` message-shape comment (`OpenAiImageClient.cs:69`) is why the message prefix must stay
    intact.
- **Not covered:**
  - `ListImageModelsAsync`, `SizeFor`/`ModelOutputSizes`, the ChatGPT plan clients, and the App's retry and
    timeout loop.
  - Real TLS, HTTP/2, proxies, compression and streaming. `HttpClient` buffering uses the default
    `ResponseContentRead`.
  - Malformed JSON or invalid base64 in a success body, which would surface as `JsonException`/`FormatException`.
  - Inline-image key casings other than `inlineData` and `inline_data`.
  - A block reason that coexists with an image.
  - Non-UTF-8 response charsets.
- Synthetic image bytes start with the PNG signature but are not decodable PNGs. Neither client inspects image
  content.
- Line references are pinned to commit `380c7be`.
- The project files (`ProviderContractCheck.csproj`, `Directory.Build.*`, `global.json`, `NuGet.Config`) were
  precreated and are unchanged. Only `Program.cs` and this README were added.
