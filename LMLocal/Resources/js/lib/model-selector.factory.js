import { ModelSelectorDialog } from '@app/dialogs/models.list.dialog.js';
import { SaveProfileDialog } from '@app/dialogs/save.profile.dialog.js';
import { UIText } from '@app/constants/app.globals.js';
import { loadBaseUrlSuggestions } from '@app/lib/base-url-suggestions.js';
import { getNextProfileId, suggestProfileName } from '@app/lib/new.profile.js';
import { normalizeUrl, providerResolver } from '@app/lib/provider.resolver.js';
import appDataService from '@app/services/app.data.service.js';
import providersStore from '@app/store/providers.store.js';
import settingsStore from '@app/store/settings.store.js';

/**
 * Asks before the settings of the active built-in provider are replaced when its address or key is not saved anywhere: returns
 * { profile } when the connection was saved as a profile, { cancelled: true } when the user cancelled, { failed: true } when the profile was not written.
 */
async function askToSaveProfile(saveProfileDialog, nextProvider) {
    const settings = settingsStore.getState();
    const activeType = String(settings.Provider || '');
    const activeId = settings.ProviderId ?? null;

    if (activeType.toLowerCase() === String(nextProvider.Provider || '').toLowerCase()
        && activeId === (nextProvider.ProviderId ?? null)) {
        return {};
    }

    if (!providersStore.getState().loaded) {
        await appDataService.getProvidersAsync();
    }

    const storeState = providersStore.getState();
    const defaultProviders = storeState.defaultProviders || [];
    const providers = storeState.providers || [];
    const all = [...defaultProviders, ...providers];

    // Settings saved by old versions have no profile ID, so the built-in provider is found by its type.
    const active = activeId === null
        ? defaultProviders.find(p => p && String(p.providerType || '').toLowerCase() === activeType.toLowerCase())
        : providerResolver.find(all, {
            type: activeType,
            id: activeId,
            baseUrl: settings.LmStudioBaseUrl,
            apiKey: settings.ApiKey,
        });
    if (!active || !defaultProviders.includes(active)) return {};

    const activeUrl = settings.LmStudioBaseUrl || '';
    const activeKey = settings.ApiKey || '';
    const ownConnection = (activeUrl.trim() !== '' || activeKey !== '')
        && (normalizeUrl(activeUrl) !== normalizeUrl(active.customBaseUrl) || activeKey !== String(active.customApiKey || ''));
    if (!ownConnection) return {};

    const savedConnection = providers.some(p => p
        && String(p.providerType || '').toLowerCase() === activeType.toLowerCase()
        && normalizeUrl(p.customBaseUrl) === normalizeUrl(activeUrl)
        && String(p.customApiKey || '') === activeKey);
    if (savedConnection) return {};

    const typeName = active.name || activeType;
    const answer = await saveProfileDialog.ask({
        providerName: typeName,
        suggestedName: suggestProfileName({
            typeKey: activeType,
            typeName,
            baseUrl: activeUrl,
            suggestions: await loadBaseUrlSuggestions(),
            takenNames: providers.map(p => p && p.name),
        }),
    });

    if (answer.action === 'cancel') return { cancelled: true };
    if (answer.action !== 'save') return {};

    const config = await appDataService.getProvidersAsync();
    const currentProviders = config.providers || [];

    // An unreadable providers.json comes back as an empty list, and saving it would erase every profile.
    if (providers.length > 0 && currentProviders.length === 0) {
        providersStore.setState({ defaultProviders, providers, loaded: true });
        return { failed: true };
    }

    const profile = {
        id: getNextProfileId(config.lastId, currentProviders),
        name: answer.name,
        providerType: activeType,
        customBaseUrl: activeUrl,
        customApiKey: activeKey,
    };
    const saved = await appDataService.updateProvidersAsync({
        providers: [...currentProviders, profile],
        lastId: profile.id,
    });

    return saved ? { profile } : { failed: true };
}

/**
 * Factory: creates a ModelSelectorDialog pre-wired with all callbacks (onRefresh, onSelect, onLoadProviders, onSaveProvider).
 */
export function createModelSelectorDialog(models, activeModel = null, supportsIsLoaded = true) {
    const dialog = new ModelSelectorDialog(models, activeModel, supportsIsLoaded);
    const saveProfileDialog = new SaveProfileDialog();

    dialog.onRefresh.on(async () => {
        return await appDataService.loadModels();
    });

    dialog.onSelect.on(async (selectedModel) => {
        if (selectedModel) {
            await appDataService.setActiveModel(
                selectedModel.id,
                selectedModel.name,
                selectedModel.supportsMaxTokens,
                selectedModel.maxTokens || 0,
            );
            await appDataService.applyActiveModelInstruction();
            return true;
        }
        return false;
    });

    dialog.onLoadProviders.on(async () => {
        const storeState = providersStore.getState();
        let providers;
        if (storeState.loaded) {
            providers = {
                defaultProviders: storeState.defaultProviders,
                providers: storeState.providers,
            };
        } else {
            providers = await appDataService.getProvidersAsync();
        }
        const settings = settingsStore.getState();
        return {
            defaultProviders: providers.defaultProviders,
            providers: providers.providers,
            Provider: settings.Provider,
            ProviderId: settings.ProviderId,
            LmStudioBaseUrl: settings.LmStudioBaseUrl,
            ApiKey: settings.ApiKey,
        };
    });

    dialog.onSaveProvider.on(async (providerFields) => {
        const asked = await askToSaveProfile(saveProfileDialog, providerFields);
        if (asked.cancelled) return { success: false, cancelled: true };
        if (asked.failed) return { success: false, error: new Error(UIText.SAVE_PROFILE_FAILED) };

        const fullSettings = settingsStore.getState();
        const saved = await appDataService.updateSettingsAsync({
            ...fullSettings,
            ...providerFields,
        });

        if (asked.profile) {
            return saved !== false
                ? { success: true, profileSaved: true }
                : { success: false, error: new Error(UIText.SETTINGS_SAVE_FAILED) };
        }
        return saved;
    });

    dialog.onLoadRecentModels.on(async () => {
        return await appDataService.getRecentModelsAsync();
    });

    return dialog;
}
