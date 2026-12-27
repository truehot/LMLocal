import { UIText } from '@app/constants/app.globals.js';
import { providerResolver } from '@app/lib/provider.resolver.js';

/**
 * Populates a <select> element with provider options and selects the matching one.
 *
 * Accepts either:
 *   { defaultProviders, providers } — from store/getProvidersAsync
 *   [...] — flat array (Autocompletions)
 *
 * Matching is by providerType + id the same way the backend resolves a profile, then by the connection. Falls back to first provider if no match. With showRemovedProvider, settings that
 * point to a profile that no longer exists get an extra "Removed provider" entry, so Save keeps the old provider values.
 */
export function populateProviderSelect(select, providers, currentSettings, options = {}) {
    const list = Array.isArray(providers)
        ? providers
        : [...(providers.defaultProviders || []), ...(providers.providers || [])];

    const savedType = currentSettings?.Provider ?? currentSettings?.providerType;
    const savedProviderId = currentSettings?.ProviderId ?? currentSettings?.providerId;
    const savedUrl = currentSettings?.LmStudioBaseUrl;
    const savedApiKey = currentSettings?.ApiKey;

    const found = providerResolver.find(list, {
        type: savedType,
        id: savedProviderId,
        baseUrl: savedUrl,
        apiKey: savedApiKey
    });

    let matchIdx = 0;
    let matched = false;

    if (found) {
        matchIdx = list.indexOf(found);
        matched = true;
    } else {
        for (let i = 0; i < list.length; i++) {
            const p = list[i];
            if (!p) continue;

            if (
                p.providerType === savedType &&
                p.customBaseUrl === savedUrl &&
                (!p.customApiKey || p.customApiKey === savedApiKey)
            ) {
                matchIdx = i;
                matched = true;
                break;
            }
        }
    }

    const showRemoved = Boolean(options.showRemovedProvider) && !matched && savedProviderId != null;

    select.innerHTML = '';
    list.forEach((provider, idx) => {
        const option = document.createElement('option');
        option.value = idx;
        option.textContent = provider.name;
        option._providerData = provider;
        if (idx === matchIdx && !showRemoved) {
            option.selected = true;
        }
        select.appendChild(option);
    });

    if (showRemoved) {
        const option = document.createElement('option');
        option.value = 'removed';
        option.textContent = UIText.PROVIDER_REMOVED;
        option.selected = true;
        select.appendChild(option);
    }

    return select.value;
}
