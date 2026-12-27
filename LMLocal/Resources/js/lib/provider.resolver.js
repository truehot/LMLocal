import settingsStore from '@app/store/settings.store.js';
import providersStore from '@app/store/providers.store.js';

export const normalizeUrl = (url) => (url || '').trim().replace(/\/+$/, '').toLowerCase();

const matchesKey = (provider, apiKey) => !provider.customApiKey || provider.customApiKey === apiKey;

/**
 * Resolves the human-readable display name of the currently active provider.
 */
export const providerResolver = {

    /**
     * Finds the profile with the given type and ID: the only match, or the best of several by base URL and API key,
     * then by a filled base URL when the address is unknown, then the first one in the list.
     */
    find(list, { type, id, baseUrl, apiKey } = {}) {
        if (!Array.isArray(list) || id === null || id === undefined) return null;

        const wantedType = (type || '').toLowerCase();
        const candidates = list.filter(p => p && p.id === id
            && (!wantedType || (p.providerType || '').toLowerCase() === wantedType));

        if (candidates.length === 0) return null;
        if (candidates.length === 1) return candidates[0];

        const url = normalizeUrl(baseUrl);
        if (url) {
            const sameUrl = candidates.filter(p => normalizeUrl(p.customBaseUrl) === url);
            if (sameUrl.length > 0) return sameUrl.find(p => matchesKey(p, apiKey)) || sameUrl[0];
            return candidates[0];
        }

        return candidates.find(p => normalizeUrl(p.customBaseUrl) !== '') || candidates[0];
    },

    getCurrentDisplayName() {
        const { Provider, ProviderId, LmStudioBaseUrl, ApiKey } = settingsStore.getState();
        if (!Provider) return null;

        const { defaultProviders, providers } = providersStore.getState();
        const all = [...(defaultProviders || []), ...(providers || [])];

        if (ProviderId != null) {
            const found = this.find(all, { type: Provider, id: ProviderId, baseUrl: LmStudioBaseUrl, apiKey: ApiKey });
            return found?.name || null;
        }

        // Legacy: no ProviderId — triple match
        const found = all.find(p => {
            if (!p) return false;
            if (p.providerType !== Provider) return false;
            if (p.customBaseUrl !== LmStudioBaseUrl) return false;
            if (p.customApiKey && p.customApiKey !== ApiKey) return false;
            return true;
        });

        return found?.name || null;
    },

    /**
     * Calls `callback(name)` whenever the resolved provider name changes.
     */
    subscribe(callback) {
        let prevName = null;

        const handler = () => {
            const name = this.getCurrentDisplayName();
            if (name === prevName) return;
            prevName = name;
            callback(name);
        };

        settingsStore.subscribe(handler);
        providersStore.subscribe(handler);

        handler();

        return () => {
            settingsStore.unsubscribe(handler);
            providersStore.unsubscribe(handler);
        };
    }
};
