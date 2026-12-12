import { createCallback } from '@app/lib/callback.js';

/**
 * SkillPopup - the list of skills that opens on "/" at the start of the input field.
 * Owns the DOM, the mouse and the keys of the list; the catalog comes from setSkills, the picked name goes out through onPick.
 */
class SkillPopup {
    /**
     * @param {{wrapper: HTMLElement}} options
     */
    constructor({ wrapper }) {
        this.onSkillsRequested = createCallback(); // a new "/" was typed: the catalog should be read again
        this.onPick = createCallback();            // (name) the picked skill

        this._wrapper = wrapper;
        this._catalog = null;  // skills given by setSkills
        this._text = '';       // last text of the field
        this._element = null;  // list element, created on demand in the input wrapper
        this._items = [];
        this._index = 0;
        this._session = false; // true while the field holds nothing but a slash name
    }

    /** Takes a fresh catalog; an open list is drawn again from it. */
    setSkills(skills) {
        this._catalog = Array.isArray(skills) ? skills : [];

        if (this._session) this._render(this._text.slice(1));
    }

    /** Name of the skill the text calls with /name, or null when the first word is not a known skill. */
    resolveSkillName(text) {
        const value = typeof text === 'string' ? text.trim() : '';
        const match = /^\/([^\s/\\]+)(\s|$)/.exec(value);
        if (!match || !Array.isArray(this._catalog)) return null;

        const name = match[1].toLowerCase();
        const skill = this._catalog.find(item => item && String(item.name || '').toLowerCase() === name);

        return skill ? skill.name : null;
    }

    /** Opens, filters or closes the list after every change of the field: it lives while the first word is a slash name. */
    update(text, editMode) {
        const value = typeof text === 'string' ? text : '';
        const isCall = value.startsWith('/') && !/\s/.test(value) && !editMode;

        this._text = value;

        if (!isCall) {
            this.hide();
            this._session = false;
            return;
        }

        if (!this._session) {
            this._session = true;
            this.onSkillsRequested.emit();
            return;
        }

        this._render(value.slice(1));
    }

    /** Keys of the open list: arrows move the selection, Enter and Tab pick, Esc closes; true when the key was handled. */
    handleKey(e) {
        if (!this._isOpen()) return false;

        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const count = this._items.length;
            if (count > 0) {
                const step = e.key === 'ArrowDown' ? 1 : -1;
                this._index = (this._index + step + count) % count;
            }
            this._renderSelection();
            return true;
        }

        if (e.key === 'Enter' || e.key === 'Tab') {
            const skill = this._items[this._index];
            if (!skill) return false;

            e.preventDefault();
            this._pick(skill.name);
            return true;
        }

        if (e.key === 'Escape') {
            e.preventDefault();
            this.hide();
            this._session = false;
            return true;
        }

        return false;
    }

    /** Hides the list but keeps the element and the catalog for the next "/". */
    hide() {
        if (this._element) this._element.classList.add('hidden');
    }

    /** Drops the element, the catalog and the handlers; the input calls it when the field goes away. */
    destroy() {
        if (this._element && this._element.parentNode) {
            this._element.parentNode.removeChild(this._element);
        }

        this.onSkillsRequested.off();
        this.onPick.off();

        this._element = null;
        this._items = [];
        this._index = 0;
        this._session = false;
        this._catalog = null;
        this._text = '';
    }

    _isOpen() {
        return !!this._element && !this._element.classList.contains('hidden');
    }

    /** Gives the picked name to the input and closes the list. */
    _pick(name) {
        this.hide();
        this._session = false;

        this.onPick.emit(name);
    }

    _render(query) {
        const element = this._ensureElement();
        if (!element) return;

        const skills = Array.isArray(this._catalog) ? this._catalog : [];
        const search = (query || '').toLowerCase();

        this._items = skills.filter(skill => skill && String(skill.name || '').toLowerCase().startsWith(search));
        this._index = 0;

        if (this._items.length === 0) {
            this.hide();
            return;
        }

        element.innerHTML = '';

        this._items.forEach((skill, index) => {
            const item = document.createElement('div');
            item.className = 'skill-popup-item';
            item.setAttribute('role', 'option');
            item.setAttribute('data-index', String(index));
            item.setAttribute('data-name', skill.name);

            const name = document.createElement('span');
            name.className = 'skill-popup-name';
            name.textContent = '/' + skill.name;
            item.appendChild(name);

            if (skill.description) {
                const description = document.createElement('span');
                description.className = 'skill-popup-description';
                description.textContent = skill.description;
                item.appendChild(description);
            }

            element.appendChild(item);
        });

        element.classList.remove('hidden');
        this._renderSelection();
    }

    _renderSelection() {
        if (!this._element) return;

        const items = this._element.querySelectorAll('.skill-popup-item');
        items.forEach((item, index) => item.classList.toggle('active', index === this._index));

        const active = items[this._index];
        if (active && typeof active.scrollIntoView === 'function') active.scrollIntoView({ block: 'nearest' });
    }

    _ensureElement() {
        if (!this._wrapper) return null;
        if (this._element) return this._element;

        const element = document.createElement('div');
        element.className = 'skill-popup hidden';
        element.setAttribute('role', 'listbox');

        element.addEventListener('mousedown', this._onMouseDown);
        element.addEventListener('click', this._onClick);
        element.addEventListener('mousemove', this._onMouseMove);

        this._wrapper.appendChild(element);
        this._element = element;

        return element;
    }

    /** Keeps the focus in the textarea, so the list is not closed before the click lands. */
    _onMouseDown = (e) => {
        if (e.target.closest('.skill-popup-item')) e.preventDefault();
    };

    _onMouseMove = (e) => {
        const item = e.target.closest('.skill-popup-item');
        if (!item) return;

        const index = Number(item.getAttribute('data-index'));
        if (Number.isNaN(index) || index === this._index) return;

        this._index = index;
        this._renderSelection();
    };

    _onClick = (e) => {
        const item = e.target.closest('.skill-popup-item');
        if (!item) return;

        this._pick(item.getAttribute('data-name'));
    };
}

export { SkillPopup };
