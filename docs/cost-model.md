# Token and cost model

## Token accounting units

Each accepted `token_count` record produces one usage event. The parser reads the incremental counts from `last_token_usage`.

| Metric | Definition |
| --- | --- |
| Input | `input_tokens` |
| Cached input | `cached_input_tokens`, a subset of input |
| Uncached input | `input_tokens - cached_input_tokens` |
| Output | `output_tokens` |
| Reasoning output | `reasoning_output_tokens`, a subset of output |
| Other output | `output_tokens - reasoning_output_tokens` |
| Canonical total tokens | `input_tokens + output_tokens` |

Each input and output token counts once. Cached input is part of input, and reasoning output is part of output.

The parser rejects events where cached input exceeds input or reasoning output exceeds output. It excludes adjacent duplicate complete cumulative snapshots, zero-breakdown snapshots and replayed usage inherited by forked agents. Totals reflect the usable local rollout records.

## Usage and cost exclusions

The app excludes events with model `codex-auto-review`, thread type `guardian_review` or role `guardian`, including historical records with any of these identifiers. It also excludes dedicated context compaction and memory consolidation sessions identified by [session metadata](architecture.md#parser-and-accounting).

Excluded events contribute no calls, tokens, speed statistics, cost or `UnpricedTokens`. They supply no filter options or detail rows. Ordinary reviewer activity and valid usage before and after a `compacted` marker remain in scope. The original rollout files stay untouched.

The parser identifies dedicated maintenance sessions when it first reads a new source. Historical queries use only the identifiers already in the ledger. The upgrade does not infer missing source data, backfill the ledger or rescan older files for these markers.

## Model categories

The table lists fixed Standard API rates in USD per 1M tokens. Pricing requires an exact, case-sensitive source model ID.

| Source model | Uncached input | Cached input | Output |
| --- | ---: | ---: | ---: |
| `gpt-6.3-astra` | 8 | 0.40 | 40 |
| `gpt-6.2-astra` | 8 | 0.40 | 40 |
| `gpt-6.2-sol` | 2 | 0.10 | 10 |
| `gpt-6.1-sol` | 2 | 0.1 | 10 |
| `gpt-6.1-terra` | 1 | 0.05 | 5 |
| `gpt-6-astra` | 10 | 1 | 50 |
| `gpt-6-sol` | 2 | 0.2 | 10 |
| `gpt-6-luna` | 0.1 | 0.01 | 0.5 |
| `gpt-5.6` | 5 | 0.5 | 30 |
| `gpt-5.6-sol` | 5 | 0.5 | 30 |
| `gpt-5.6-terra` | 2 | 0.2 | 12 |
| `gpt-5.6-luna` | 0.2 | 0.02 | 1.2 |
| `gpt-5.5` | 5 | 0.5 | 30 |
| `gpt-5.4` | 2.5 | 0.25 | 15 |
| `gpt-5.4-mini` | 0.75 | 0.075 | 4.5 |
| `gpt-5.4-nano` | 0.2 | 0.02 | 1.25 |

The `gpt-5.6` alias uses the GPT-5.6 Sol rate. After the exclusions above, the dashboard lists each well-formed GPT ID separately, including `gpt-reserve` and new variants. After `gpt-`, IDs contain lowercase ASCII letters or digits in groups separated by a single `.` or `-`. An unlisted ID never inherits a similar model's price. The exact value `unknown` appears under `Unknown attribution`. All remaining IDs appear under `Others`.

Unpriced events count toward token totals and `UnpricedTokens`. Their cost is excluded from both baseline and adjusted totals. The dashboard shows the unpriced token count for the current selection and each affected model row. Queries apply the current rate table to original IDs stored in the ledger. Updating rates or recognizing new model IDs does not require reparsing historical files.

Standard rates for [GPT-6.3 Astra](https://developers.openai.com/api/docs/models/gpt-6.3-astra), [GPT-6.2 Astra](https://developers.openai.com/api/docs/models/gpt-6.2-astra) and [GPT-6.2 Sol](https://developers.openai.com/api/docs/models/gpt-6.2-sol) follow the official model pages. GPT-5.6 retains the Standard rates from OpenAI's 2026-07-30 price-performance announcement. The app does not automatically adopt promotions or later price changes.

## Cost calculation

For events subject to pricing, the four components of the baseline cost use Standard rates.

```text
baselineUncachedInput = (input - cachedInput) * inputRate / 1,000,000
baselineCachedInput   = cachedInput * cachedInputRate / 1,000,000
baselineReasoning     = reasoningOutput * outputRate / 1,000,000
baselineOtherOutput   = (output - reasoningOutput) * outputRate / 1,000,000
baselineTotal         = sum of the four baseline components
```

The app currently omits long-context surcharges for every model, including historical usage. Each priced event uses the same rates at every input length. One speed multiplier applies to all four baseline components.

| Observed tier | Model | Speed multiplier |
| --- | --- | ---: |
| Standard or Unknown | All listed IDs | 1x |
| Fast | `gpt-6.3-astra`, `gpt-6.2-astra`, `gpt-6.2-sol` | 2x |
| Fast | All other listed IDs | 2.5x |
| Ultrafast | `gpt-6.2-astra`, `gpt-6.2-sol` | 6x |
| Ultrafast | `gpt-6-astra`, `gpt-6.1-sol` | 8x |
| Ultrafast | All other IDs, including `gpt-6.3-astra` | Unpriced |

For each priced event, `actualTotal = baselineTotal * speedMultiplier`. The four displayed components already include any Fast or Ultrafast premium. The premium equals `actualTotal - baselineTotal`.

The dashboard reports `sum(actualTotal) / sum(baselineTotal)` as `加速费用倍率` in the summary and `速度费用倍率` in the model and role tables. The ratio is cost-weighted and is absent when the baseline total is zero.

## Observed service tier

The parser reads `event_msg.thread_settings_applied.thread_settings.service_tier` for the snapshot's owning thread. `priority` and `fast` map to Fast, `ultrafast` to Ultrafast, and `default` and `standard` to Standard. Missing, null, malformed or unrecognized values are Unknown and clear any previous speed setting for future turns. Each turn retains the observed setting captured at its start. Later snapshots apply to subsequent turns. This matches the main thread's turn configuration behavior. Subagents can inherit a changed root setting between steps without a new child snapshot, so their actual tier cannot always be recovered. Copied ancestor settings do not establish the child thread's mode.

Snapshots only record the selected setting. Rollout token records do not contain the tier confirmed by the response. Unknown tiers incur no speed surcharge. `FastCalls` and `FastTokens` include both Fast and Ultrafast events, even on unpriced models. Multipliers never affect raw token counts. Missing historical settings cannot be recovered from the current Codex configuration.

## Scope of the estimate

There is no separate charge for `cache_write_input_tokens`. The estimate excludes tool-call charges, subscription charges, taxes, discounts and credits. These calculations reflect the app's estimation policy and may differ from an API invoice or Plus/Pro subscription usage.

## Time, filters and percentages

The WinUI view model converts Singapore local control values to UTC and queries the half-open range `[startUtc, endUtc)`. Model and subject facets are calculated over the selected time range and main-thread scope before the current model/subject selection, so one filter does not make the other filter's choices disappear. The main-thread filter accepts a complete UUIDv7 session ID, uses an exact main `ConversationId` as its root, and includes every descendant-agent event.

USD values are shown to one decimal place. A price share is `group.cost.total / selected.summary.cost.total`. A selection with zero total cost has no meaningful positive price share.
