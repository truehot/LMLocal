import { UIText } from '@app/constants/app.globals.js';

/**
 * Asks whether the connection of a built-in provider should be saved as a profile before the settings are replaced.
 * Resolves with { action: 'save', name }, { action: 'skip' } or { action: 'cancel' }. Escape resolves as cancel; an empty name keeps the question open.
 */
export class SaveProfileDialog {
    ask({ providerName, suggestedName }) {
        const dialog = document.getElementById('save-profile-dialog');
        if (!dialog) throw new Error('Dialog #save-profile-dialog not found');

        const title = dialog.querySelector('#save-profile-title');
        const message = dialog.querySelector('#save-profile-message');
        const hint = dialog.querySelector('#save-profile-hint');
        const nameLabel = dialog.querySelector('#save-profile-name-label');
        const nameInput = dialog.querySelector('#save-profile-name');
        const confirmBtn = dialog.querySelector('#save-profile-confirm');
        const skipBtn = dialog.querySelector('#save-profile-skip');
        const cancelBtn = dialog.querySelector('#save-profile-cancel');

        if (!nameInput || !confirmBtn || !skipBtn || !cancelBtn) {
            throw new Error('Missing #save-profile-dialog elements');
        }

        if (title) title.textContent = UIText.SAVE_PROFILE_TITLE;
        if (message) message.textContent = UIText.SAVE_PROFILE_MESSAGE.replace('{provider}', String(providerName || ''));
        if (hint) hint.textContent = UIText.SAVE_PROFILE_HINT;
        if (nameLabel) nameLabel.textContent = UIText.SAVE_PROFILE_NAME_LABEL;

        confirmBtn.textContent = UIText.SAVE_PROFILE_CONFIRM;
        skipBtn.textContent = UIText.SAVE_PROFILE_SKIP;
        cancelBtn.textContent = UIText.SAVE_PROFILE_CANCEL;

        nameInput.value = suggestedName || '';

        return new Promise((resolve) => {
            let answered = false;

            const finish = (result) => {
                if (answered) return;
                answered = true;

                confirmBtn.onclick = null;
                skipBtn.onclick = null;
                cancelBtn.onclick = null;
                nameInput.onkeydown = null;
                dialog.onclose = null;

                if (dialog.open) dialog.close();
                resolve(result);
            };

            confirmBtn.onclick = () => {
                const name = nameInput.value.trim();
                if (name === '') {
                    nameInput.focus();
                    return;
                }
                finish({ action: 'save', name });
            };
            skipBtn.onclick = () => finish({ action: 'skip' });
            cancelBtn.onclick = () => finish({ action: 'cancel' });
            nameInput.onkeydown = (event) => {
                if (event.key !== 'Enter') return;
                event.preventDefault();
                confirmBtn.click();
            };
            // The close event comes late: one from the previous question must not cancel this one.
            dialog.onclose = () => { if (!dialog.open) finish({ action: 'cancel' }); };

            dialog.showModal();
            nameInput.focus();
            nameInput.select();
        });
    }
}
