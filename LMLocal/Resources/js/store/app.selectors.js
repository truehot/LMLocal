import { AppStatus } from '@app/store/app.status.js';

// Statuses of an answer that is being produced: tokens flow or tools run.
const GENERATING_STATUSES = [
    AppStatus.PROCESSING,
    AppStatus.THINKING,
    AppStatus.STREAMING,
    AppStatus.EXECUTING,
    AppStatus.STEPPING,
    AppStatus.RESPONDING,
    AppStatus.FINISHING
];

export const appSelectors = {
    isTerminal: (status) => [AppStatus.OFFLINE, AppStatus.IDLE, AppStatus.ERROR].includes(status),
    // Busy unless the status is terminal (IDLE/ERROR/OFFLINE): includes STOPPING, CONNECTING, COMPACTING, etc.
    isBusy: (status) => ![AppStatus.IDLE, AppStatus.ERROR, AppStatus.OFFLINE].includes(status),
    // Generating during active token flow or tool activity (incl. progress steps)
    isGenerating: (status) => GENERATING_STATUSES.includes(status),
    // Stop is accepted while an answer is generated or the history is summarized; COMPACTING stays out of
    // isGenerating, which the chat controller uses to finish an answer at the IDLE transition.
    canStop: (status) => GENERATING_STATUSES.includes(status) || status === AppStatus.COMPACTING,
    // Can send requests when online
    canSend: (status) => [AppStatus.IDLE, AppStatus.ERROR].includes(status),
};
