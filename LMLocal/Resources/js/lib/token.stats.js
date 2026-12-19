import { UIText } from '@app/constants/app.globals.js';
import { formatTokens, formatDuration, formatSpeed } from '@app/lib/formatting.js';
const TREND_UP_ICON =
    '<svg xmlns="http://www.w3.org/2000/svg" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="20" x2="18" y2="10"></line><line x1="12" y1="20" x2="12" y2="4"></line><line x1="6" y1="20" x2="6" y2="14"></line></svg>';

/** Parts of a statistics line: tokens, the cached part, the speed when there is one and the elapsed time. */
function statsParts(stats) {
    const answerTokens = stats?.answerTokens || 0;
    const parts = [`${formatTokens(answerTokens)} ${UIText.TEXT_TOKENS}`];
    if (stats?.cachedTokens) {
        parts.push(`${UIText.TEXT_TOKENS_CACHED} ${formatTokens(stats.cachedTokens)}`);
    }
    if (stats?.tokenSpeed > 0) {
        parts.push(`${formatSpeed(stats.tokenSpeed)} ${UIText.TEXT_TOKENS_PER_SECOND}`);
    }
    if (stats?.elapsedMs > 0) {
        parts.push(formatDuration(stats.elapsedMs));
    }
    return parts;
}

/**
 * Formats token statistics into a compact human-readable HTML string.
 */
export function formatTokenStats(stats) {
    return `${TREND_UP_ICON}${statsParts(stats).join(UIText.TOKEN_STATS_SEPARATOR)}`;
}

/**
 * Token numbers of a summary: the total without reasoning, the cached part and the time it took; null when the summary reported no tokens.
 */
export function toSummaryTokenStats(stats) {
    const totalTokens = Number(stats?.totalTokens);
    if (!Number.isFinite(totalTokens) || totalTokens <= 0) return null;

    return {
        answerTokens: Math.max(0, totalTokens - (stats.reasoningTokens || 0)),
        cachedTokens: stats.cachedTokens || 0,
        elapsedMs: stats.durationMs || 0
    };
}

/**
 * Formats the statistics of the history summary written after an answer: the same numbers without speed, under a label that tells the line apart from the answer.
 */
export function formatSummaryStats(stats) {
    return `${TREND_UP_ICON}${[UIText.TEXT_HISTORY_SUMMARIZED, ...statsParts(stats)].join(UIText.TOKEN_STATS_SEPARATOR)}`;
}
