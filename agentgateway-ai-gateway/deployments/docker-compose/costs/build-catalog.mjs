#!/usr/bin/env node
// Generates the AgentGateway model cost catalog from the LiteLLM pricing
// dataset (https://github.com/BerriAI/litellm/blob/main/model_prices_and_context_window.json).
//
// The output matches the catalog schema that the deployed AgentGateway release
// accepts, which is narrower than the published docs:
//   input, output, cacheRead, cacheWrite, reasoning  -> rates (USD per 1M tokens)
//   input_cost_per_audio_token / output_cost_per_audio_token -> inputAudio / outputAudio
//   *_above_<N>k_tokens                              -> tiers[].contextOver
//
// Deliberately dropped because the proxy rejects them as unknown fields:
//   cacheWriteDetails, perPage, perAudioMinute, serviceTier tiers, limits,
//   name, released, status, modalities, capabilities, reasoning
//
// The output also has no `metadata` block, so AgentGateway treats it as an
// overlay on its built-in catalog instead of a dated base catalog.
//
// Usage:
//   node build-catalog.mjs [input.json] [output.json]
// Defaults: the LiteLLM file in the current directory, and ./catalog.json.

import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const inputPath = resolve(process.argv[2] ?? 'model_prices_and_context_window.json');
const outputPath = resolve(process.argv[3] ?? join(here, 'catalog.json'));

// LiteLLM provider ids -> AgentGateway provider ids. Providers that
// AgentGateway has no first-class integration for are skipped.
const PROVIDERS = new Map(
  Object.entries({
    openai: 'openai',
    anthropic: 'anthropic',
    azure: 'azure',
    azure_ai: 'azure',
    azure_text: 'azure',
    gemini: 'gcp.gemini',
    vertex_ai: 'gcp.vertex_ai',
    bedrock: 'aws.bedrock',
    bedrock_converse: 'aws.bedrock',
    bedrock_mantle: 'aws.bedrock',
    baseten: 'baseten',
    cerebras: 'cerebras',
    cohere: 'cohere',
    cohere_chat: 'cohere',
    github_copilot: 'copilot',
    copilot: 'copilot',
    coreweave: 'coreweave',
    deepinfra: 'deepinfra',
    deepseek: 'deepseek',
    fireworks_ai: 'fireworks',
    groq: 'groq',
    huggingface: 'huggingface',
    meta: 'meta',
    meta_llama: 'meta',
    mistral: 'mistral',
    codestral: 'mistral',
    nebius: 'nebius',
    ollama: 'ollama',
    openrouter: 'openrouter',
    perplexity: 'perplexity',
    togetherai: 'togetherai',
    together_ai: 'togetherai',
    typesafe: 'typesafe',
    xai: 'xai',
  })
);

// `vertex_ai-anthropic_models`, `fireworks_ai-embedding-models`, and similar
// variant ids map to the same AgentGateway provider.
function mapProvider(id) {
  if (!id) return undefined;
  if (PROVIDERS.has(id)) return PROVIDERS.get(id);
  const base = id.split('-')[0];
  return PROVIDERS.get(base);
}

const PER_MILLION = 1e6;

// Per-token USD -> USD per 1M tokens, as an exact decimal string. The proxy
// rejects a rate with more than six fractional digits, so round and drop
// trailing zeros.
function rate(value) {
  if (typeof value !== 'number' || !Number.isFinite(value) || value <= 0) return undefined;
  const scaled = Number((value * PER_MILLION).toFixed(6));
  return scaled > 0 ? String(scaled) : undefined;
}

const RATE_FIELDS = {
  input: 'input_cost_per_token',
  output: 'output_cost_per_token',
  cacheRead: 'cache_read_input_token_cost',
  cacheWrite: 'cache_creation_input_token_cost',
  reasoning: 'output_cost_per_reasoning_token',
  inputAudio: 'input_cost_per_audio_token',
  outputAudio: 'output_cost_per_audio_token',
};

const TIER_RATE_FIELDS = {
  input: 'input_cost_per_token',
  output: 'output_cost_per_token',
  cacheRead: 'cache_read_input_token_cost',
  cacheWrite: 'cache_creation_input_token_cost',
};

function buildRates(entry) {
  const rates = {};
  for (const [name, field] of Object.entries(RATE_FIELDS)) {
    const value = rate(entry[field]);
    if (value) rates[name] = value;
  }
  // Cache-hit pricing is the same notion as cacheRead.
  if (!rates.cacheRead) {
    const value = rate(entry.input_cost_per_token_cache_hit);
    if (value) rates.cacheRead = value;
  }
  return Object.keys(rates).length > 0 ? rates : undefined;
}

// *_above_<N>k_tokens -> contextOver N*1000. Tiers must be ordered by
// strictly increasing contextOver.
function buildTiers(entry) {
  const tiers = new Map();

  for (const [name, value] of Object.entries(entry)) {
    const match = /^([a-z_]+)_above_(\d+)k_tokens$/.exec(name);
    if (!match) continue;
    const [, prefix, thousands] = match;
    const rateName = Object.keys(TIER_RATE_FIELDS).find(
      (key) => prefix === TIER_RATE_FIELDS[key]
    );
    if (!rateName) continue;
    const contextOver = Number(thousands) * 1000;
    const tier = tiers.get(contextOver) ?? { contextOver, rates: {} };
    const scaled = rate(value);
    if (scaled) tier.rates[rateName] = scaled;
    tiers.set(contextOver, tier);
  }

  const ordered = [...tiers.values()]
    .filter((tier) => Object.keys(tier.rates).length > 0)
    .sort((a, b) => a.contextOver - b.contextOver);
  return ordered.length > 0 ? ordered : undefined;
}

function modelName(key) {
  const slash = key.indexOf('/');
  if (slash < 0) return key;
  const prefix = key.slice(0, slash);
  if (!PROVIDERS.has(prefix)) return key;
  return key.slice(slash + 1);
}

const dataset = JSON.parse(readFileSync(inputPath, 'utf8'));
const providers = {};
const stats = { entries: 0, skippedProvider: 0, skippedNoRates: 0, skippedAlias: 0, skippedKey: 0 };

for (const key of Object.keys(dataset).sort()) {
  stats.entries++;
  const entry = dataset[key];
  if (entry.alias_of) {
    stats.skippedAlias++;
    continue;
  }
  const provider = mapProvider(entry.litellm_provider);
  if (!provider) {
    stats.skippedProvider++;
    continue;
  }
  // Commitment levels and wildcard placeholders are not routable model ids.
  if (key.includes('*') || key.includes('commitment')) {
    stats.skippedKey++;
    continue;
  }

  const rates = buildRates(entry);
  if (!rates) {
    stats.skippedNoRates++;
    continue;
  }

  const name = modelName(key);
  const model = { rates };
  const tiers = buildTiers(entry);
  if (tiers) model.tiers = tiers;

  providers[provider] ??= { models: {} };
  // Identical provider/model ids can come from several platform ids, such as
  // azure and azure_ai. Keep the first priced entry and ignore later ones.
  providers[provider].models[name] ??= model;
}

const sorted = {};
for (const provider of Object.keys(providers).sort()) {
  const models = providers[provider].models;
  const ordered = {};
  for (const name of Object.keys(models).sort()) ordered[name] = models[name];
  sorted[provider] = { models: ordered };
}

writeFileSync(outputPath, JSON.stringify({ providers: sorted }, null, 2) + '\n');

const modelCount = Object.values(sorted).reduce(
  (total, provider) => total + Object.keys(provider.models).length,
  0
);
console.log(
  `wrote ${outputPath}: ${Object.keys(sorted).length} providers, ${modelCount} models`
);
console.log(
  `skipped ${stats.skippedProvider} non-AgentGateway providers, ` +
    `${stats.skippedNoRates} models without a priceable rate, ` +
    `${stats.skippedAlias} aliases, ${stats.skippedKey} non-routable ids`
);
