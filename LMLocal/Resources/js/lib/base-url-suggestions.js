/**
 * URL of the JSON resource with known provider base URLs.
 */
const BASE_URLS_URL = 'https://app.local/json/provider-base-urls.json';

/**
 * Provider type that has no fixed base URL and relies on the suggestion list.
 */
const OPENAI_COMPATIBLE_TYPE = 'openai';

let cachedRequest = null;

/**
 * Returns an empty suggestion set.
 */
function emptySuggestions() {
    return { typeBaseUrls: {}, openaiCompatible: [] };
}

/**
 * Normalizes a base URL for comparisons: trimmed, without trailing slashes and lower case.
 */
function normalizeBaseUrl(url) {
    return String(url || '').trim().replace(/\/+$/, '').toLowerCase();
}

/**
 * Reads the suggestion set from the JSON resource, falling back to an empty set on failure.
 */
async function fetchBaseUrlSuggestions() {
    const result = emptySuggestions();

    try {
        const response = await fetch(BASE_URLS_URL);
        if (!response || !response.ok) {
            return result;
        }

        const data = await response.json();

        if (data?.typeBaseUrls && typeof data.typeBaseUrls === 'object') {
            for (const [type, url] of Object.entries(data.typeBaseUrls)) {
                if (typeof url === 'string' && url.trim() !== '') {
                    result.typeBaseUrls[type.toLowerCase()] = url.trim();
                }
            }
        }

        if (Array.isArray(data?.openaiCompatible)) {
            for (const item of data.openaiCompatible) {
                if (!item || !item.name || !item.baseUrl) continue;
                result.openaiCompatible.push({ name: String(item.name), baseUrl: String(item.baseUrl) });
            }
            result.openaiCompatible.sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
        }
    } catch (error) {
        console.warn('Failed to load provider base URLs:', error);
    }

    return result;
}

/**
 * Loads the suggestion set once per page and returns the cached instance.
 */
export function loadBaseUrlSuggestions() {
    if (!cachedRequest) {
        cachedRequest = fetchBaseUrlSuggestions();
    }
    return cachedRequest;
}

/**
 * Returns the base URL known for a provider type: the built-in profile URL first, then the JSON entry.
 */
export function getKnownBaseUrl(type, defaultProviders, data) {
    if (!type) return '';

    const key = String(type).toLowerCase();

    if (Array.isArray(defaultProviders)) {
        const builtIn = defaultProviders.find(p => p
            && String(p.providerType || '').toLowerCase() === key
            && normalizeBaseUrl(p.customBaseUrl) !== '');
        if (builtIn) return String(builtIn.customBaseUrl).trim();
    }

    const fromResource = data?.typeBaseUrls?.[key];
    return typeof fromResource === 'string' ? fromResource : '';
}

/**
 * Fills the datalist with OpenAI compatible suggestions, or clears it for any other provider type.
 */
export function fillBaseUrlSuggestions(datalist, type, data) {
    if (!datalist) return;

    datalist.replaceChildren();

    if (String(type || '').toLowerCase() !== OPENAI_COMPATIBLE_TYPE) return;

    const items = Array.isArray(data?.openaiCompatible) ? data.openaiCompatible : [];
    for (const item of items) {
        const option = document.createElement('option');
        option.value = item.baseUrl;
        datalist.appendChild(option);
    }
}

/**
 * Returns the URL to show after the provider type changes: a type with a single fixed URL always gets it, otherwise a user-typed URL stays untouched.
 */
export function resolveBaseUrlOnTypeChange(currentUrl, prevType, newType, defaultProviders, data) {
    const fixedUrl = data?.typeBaseUrls?.[String(newType || '').toLowerCase()];
    if (typeof fixedUrl === 'string' && fixedUrl !== '') {
        return fixedUrl;
    }

    const current = normalizeBaseUrl(currentUrl);
    const knownPrevious = normalizeBaseUrl(getKnownBaseUrl(prevType, defaultProviders, data));

    if (current === '' || current === knownPrevious) {
        return getKnownBaseUrl(newType, defaultProviders, data);
    }

    return currentUrl;
}
