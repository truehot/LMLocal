import { UIText } from '@app/constants/app.globals.js';

const BYTE_UNITS = ['KB', 'MB', 'GB', 'TB'];

/**
 * Formats a size in bytes; a value that would round to 1024 moves to the next unit (`1.00 MB`, not `1024 KB`).
 */
export function formatBytes(bytes) {
    const num = Number(bytes);
    if (!Number.isFinite(num) || num < 0) return "";
    if (num < 1024) return `${num} B`;

    let value = num / 1024;
    let unitIndex = 0;

    while (Math.round(value) >= 1024 && unitIndex < BYTE_UNITS.length - 1) {
        value /= 1024;
        unitIndex++;
    }

    const decimals = value < 10
        ? 2
        : value < 100 ? 1 : 0;
    return `${value.toFixed(decimals)} ${BYTE_UNITS[unitIndex]}`;
}

/**
 * Formats a token count, e.g. `950`, `12.5k`, `3.2m`. From 999 950 up it would round to `1000.0k`, so it is shown in millions.
 */
export function formatTokens(n, millionDecimals = 1) {
    const num = Number(n);
    if (!Number.isFinite(num)) return "";
    const abs = Math.abs(num);
    if (abs < 1000) return String(num);
    if (abs < 999_950) return (num / 1000).toFixed(num % 1000 === 0 ? 0 : 1) + 'k';
    return (num / 1_000_000).toFixed(millionDecimals) + 'm';
}

/**
 * Rounds a value expressed in percent to whole percent.
 */
export function roundPercent(value) {
    const num = Number(value);
    if (!Number.isFinite(num)) return 0;
    return Math.round(num);
}

/**
 * Formats a value expressed in percent, e.g. `73%`.
 */
export function formatPercent(value) {
    return `${roundPercent(value)}%`;
}

/**
 * Formats a token rate (tokens per second) with one decimal place, e.g. `42.0`.
 */
export function formatSpeed(value) {
    const num = Number(value);
    if (!Number.isFinite(num)) return "";
    return num.toFixed(1);
}

export function formatPrice(value, curr = '$') {
    const num = Number(value);
    if (!Number.isFinite(num)) return "";
    return curr + num.toFixed(2);
}

/**
* Formats a duration in milliseconds as a compact human-readable string. Below a minute it keeps one decimal
* (`12.3s`) for the answer stats; `wholeSeconds` gives whole values (`12s`) for the live counter.
* From 59.95 seconds up the decimal form would round to `60.0s`, so it is shown as `1m 0s`.
*/
export function formatDuration(ms, wholeSeconds = false) {
    const totalSeconds = Math.max(0, ms) / 1000;

    if (totalSeconds < (wholeSeconds ? 60 : 59.95)) {
        const seconds = wholeSeconds ? Math.floor(totalSeconds) : totalSeconds.toFixed(1);
        return `${seconds}${UIText.TEXT_TIME_SECONDS}`;
    }

    const roundedTotalSeconds = Math.round(totalSeconds);
    const minutes = Math.floor(roundedTotalSeconds / 60);
    const seconds = roundedTotalSeconds % 60;

    if (minutes < 60) {
        return `${minutes}${UIText.TEXT_TIME_MINUTES} ${seconds}${UIText.TEXT_TIME_SECONDS}`;
    }

    const hours = Math.floor(minutes / 60);
    const remMinutes = minutes % 60;
    return `${hours}${UIText.TEXT_TIME_HOURS} ${remMinutes}${UIText.TEXT_TIME_MINUTES}`;
}

const relativeTime = new Intl.RelativeTimeFormat('en', { numeric: 'auto', style: 'narrow' });

const MINUTE_MS = 60 * 1000;
const HOUR_MS = 60 * MINUTE_MS;
const DAY_MS = 24 * HOUR_MS;

/**
 * Difference in local calendar days, so `yesterday` means yesterday on the wall clock and not 24 hours back.
 */
function calendarDaysBetween(from, to) {
    const startOfDay = day => new Date(day.getFullYear(), day.getMonth(), day.getDate()).getTime();
    return Math.round((startOfDay(to) - startOfDay(from)) / DAY_MS);
}

/**
 * Short label of a message time: `now`, `5m ago`, `3h ago`, `yesterday`, `4d ago` for the last week, then the date
 * (`18 Nov`, with the year when it is not the current one).
 */
export function formatMessageTime(date, now = new Date()) {
    const value = date instanceof Date ? date : new Date(date);
    if (Number.isNaN(value.getTime())) return '';

    const elapsed = Math.max(0, now.getTime() - value.getTime());

    if (elapsed < MINUTE_MS) return relativeTime.format(0, 'second');
    if (elapsed < HOUR_MS) return relativeTime.format(-Math.floor(elapsed / MINUTE_MS), 'minute');
    if (elapsed < DAY_MS) return relativeTime.format(-Math.floor(elapsed / HOUR_MS), 'hour');

    const days = calendarDaysBetween(value, now);

    if (days <= 1) return relativeTime.format(-1, 'day');
    if (days < 7) return relativeTime.format(-days, 'day');

    return value.getFullYear() === now.getFullYear()
        ? value.toLocaleDateString('en-GB', { day: 'numeric', month: 'short' })
        : value.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' });
}
