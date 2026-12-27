/**
 * Helper for a new provider profile: its ID and a name that is free in the list.
 */

const OPENAI_COMPATIBLE_TYPE = 'openai';

/**
 * Returns the ID of a new profile: one above the last given ID and the IDs in the list, but never below 100. Lower IDs were handed out before and may already belong to a built-in profile.
 */
export function getNextProfileId(lastId, profiles = []) {
    const highest = profiles.reduce((max, p) => Math.max(max, Number(p?.id) || 0), Number(lastId) || 0);
    return Math.max(highest + 1, 100);
}

/**
 * Returns the lower-case host with its port, or null when the address is empty or cannot be parsed.
 */
function parseHost(url) {
    const raw = String(url || '').trim();
    if (raw === '') return null;

    let parsed;
    try {
        parsed = new URL(raw);
    } catch {
        return null;
    }

    return parsed.host ? parsed.host.toLowerCase() : null;
}

/**
 * Returns the name of the service whose base URL has the same host, or an empty string when none matches. The path of the address does not matter.
 */
function findServiceName(typeKey, host, suggestions) {
    if (String(typeKey || '').toLowerCase() !== OPENAI_COMPATIBLE_TYPE) return '';

    const items = Array.isArray(suggestions?.openaiCompatible) ? suggestions.openaiCompatible : [];
    const found = items.find(item => parseHost(item?.baseUrl) === host);
    return found && found.name ? String(found.name) : '';
}

/**
 * Returns a free profile name: the known service name, otherwise the provider type with the server host, otherwise the type name alone. A taken name gets a number: "Groq 2".
 */
export function suggestProfileName({ typeKey, typeName, baseUrl, suggestions, takenNames } = {}) {
    const name = String(typeName || '').replace(/\s*\((?:local|cloud)\)$/i, '').trim() || String(typeKey || '');
    const host = parseHost(baseUrl);
    const service = host ? findServiceName(typeKey, host, suggestions) : '';
    const base = service || (host ? `${name} (${host})` : name);

    const taken = new Set((takenNames || []).map(item => String(item || '').trim().toLowerCase()));
    if (!taken.has(base.toLowerCase())) return base;

    let index = 2;
    while (taken.has(`${base} ${index}`.toLowerCase())) index += 1;
    return `${base} ${index}`;
}
