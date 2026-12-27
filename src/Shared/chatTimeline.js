// Geometry only. Neither text nor identifiers cross JS interop.
class ChatFeed extends HTMLElement {
    connectedCallback() {
        this.viewport = this.parentElement;
        this.follow = true;
        this.bottom = 0;
        this.positions = new Map();
        this.viewport.addEventListener('scroll', this.onScroll, { passive: true });
        this.resize = new ResizeObserver(() => this.align());
        this.resize.observe(this);
        this.resize.observe(this.viewport);
        // A window shift can replace equally tall rows without triggering ResizeObserver.
        this.changes = new MutationObserver(() => this.align());
        this.changes.observe(this, { childList: true, attributeFilter: ['data-start', 'data-end', 'data-count'] });
    }

    disconnectedCallback() {
        clearTimeout(this.timer);
        this.timer = null;
        this.resize.disconnect();
        this.changes.disconnect();
        this.viewport.removeEventListener('scroll', this.onScroll);
        this.positions.clear();
        this.restore = null;
        this.refocus = null;
        this.owner = null;
    }

    onScroll = () => {
        const view = this.viewport;
        this.previousTop = view.scrollTop;
        this.follow = Math.min(this.bottom, view.scrollHeight - view.clientHeight) - view.scrollTop <= 32;
        if (!this.virtual || this.timer || this.pending) return;
        // Let the browser paint the scrolled frame before starting a WASM render.
        // The overscan buffer covers this delay. Read the latest scroll position once.
        this.timer = setTimeout(() => {
            this.timer = null;
            this.checkWindow();
        }, 0);
    };

    checkWindow() {
        if (!this.owner || this.pending || !this.virtual || !this.isConnected) return;
        const view = this.viewport;
        const { start, end, count } = this.dataset;
        const capacity = end - start;
        const top = view.scrollTop;
        const bottom = top + view.clientHeight;
        const height = this.lastBottom - this.firstTop;
        const margin = Math.min(2000, (height - view.clientHeight) / 4);
        if (margin <= 0) {
            this.owner.invokeMethodAsync('ShowRows', -1).catch(() => {});
            return;
        }
        // Leave overscan on both sides even when a tall viewport fits most of the rows.
        // Shorter local steps cause frequent component rotations and increase allocation pressure.
        const spare = capacity * (height - view.clientHeight) / height;
        const step = this.local ? Math.max(1, Math.min(12, Math.floor(spare / 2))) : capacity / 2;
        const buffer = Math.min(step, capacity / 3);
        let next;
        // Overscan in physical pixels so a very tall message does not trigger a render loop.
        if (this.restore) {
            next = this.restore.index - capacity / 2;
        } else if (this.follow && +end < +count) {
            next = +count - capacity;
        } else if (+start && top < this.firstTop + margin) {
            next = +start - Math.max(step, Math.ceil((this.firstTop - top) / this.estimate) + buffer);
        } else if (+end < +count && bottom > this.lastBottom - margin) {
            next = +start + Math.max(step, Math.ceil((bottom - this.lastBottom) / this.estimate) + buffer);
        } else {
            return;
        }

        next = Math.max(0, Math.min(+count - capacity, Math.round(next)));
        // A pointer-focused control must not become the action of an unrelated row.
        const focused = this.local && this.ownerDocument.activeElement?.closest('article');
        if (focused && focused.parentElement === this) {
            const index = +start + Array.prototype.indexOf.call(this.children, focused);
            if (index < next || index >= next + capacity) {
                view.focus({ preventScroll: true });
            } else {
                // Blazor restores focus before the new spacers have been applied.
                // Ignore that temporary scroll when anchoring the retained row.
                this.refocus = this.ownerDocument.activeElement;
                this.focusTop = top;
            }
        }

        this.pending = true;
        this.owner.invokeMethodAsync('ShowRows', next).catch(() => {}).finally(() => {
            this.pending = false;
            this.refocus = null;
            // A second jump may have arrived in flight, especially over a server circuit.
            if (start !== this.dataset.start) requestAnimationFrame(() => this.checkWindow());
        });
    }

    align() {
        const view = this.viewport;
        if (!this.isConnected || !view.clientHeight) return;
        const before = +this.dataset.start;
        const after = this.dataset.count - this.dataset.end;
        const wasVirtual = this.virtual;
        this.virtual = before > 0 || after > 0;
        const first = this.firstElementChild;
        const head = first?.classList.contains('skopka-chat__load-older') ? first.nextElementSibling : first;
        const tail = this.lastElementChild;
        if (this.refocus && this.ownerDocument.activeElement === this.refocus) view.scrollTop = this.focusTop;
        // A prepend can render before the browser delivers the reader's scroll event.
        // Accept an upward move, but ignore clamping at the new layout's lower edge.
        if (view.scrollTop < this.previousTop - 1 && view.scrollTop < view.scrollHeight - view.clientHeight - 1) {
            this.previousTop = view.scrollTop;
            this.follow = this.bottom - view.scrollTop <= 32;
        }
        // The browser may already have clamped scrollTop after removing the old rows.
        const top = !wasVirtual && this.virtual ? this.previousTop ?? view.scrollTop : view.scrollTop;
        if (this.virtual && head) {
            // Derive an initial estimate once. Use measured positions of retained rows for
            // subsequent moves, including replies, multiline items and browser zoom.
            const measured = (tail.offsetTop + tail.offsetHeight - head.offsetTop) / (this.dataset.end - before);
            // Firefox clips very tall layouts. Scale only the off-screen spacers,
            // leaving room for the mounted cards and using the same scale for jumps.
            this.estimate = Math.min(this.estimate ?? Math.max(64, measured), 15000000 / this.dataset.count);
            this.style.paddingBlockStart = before ? Math.round(before * this.estimate) + 'px' : '';
            this.style.paddingBlockEnd = after ? Math.round(after * this.estimate) + 'px' : '';
        } else if (this.estimate) {
            this.style.paddingBlockStart = '';
            this.style.paddingBlockEnd = '';
            this.estimate = null;
        }

        if (!this.follow && !wasVirtual && this.virtual && this.positions.has(head)) {
            // On the first bounded render the reader may be outside the chosen window.
            // Infer the old-to-new index shift from the retained head (including prepends).
            const rows = [...this.positions.keys()];
            const shift = before - rows.indexOf(head);
            const closest = rows.reduce((a, b) =>
                Math.abs(this.positions.get(a) - top) <= Math.abs(this.positions.get(b) - top) ? a : b);
            if (closest.parentElement !== this) {
                this.restore = { index: rows.indexOf(closest) + shift, offset: this.positions.get(closest) - top };
            }
        }

        if (!this.virtual || this.restore?.index >= +this.dataset.count) this.restore = null;
        if (this.restore) {
            const index = this.restore.index - before;
            if (index >= 0 && index < this.dataset.end - before) {
                const row = this.children[index + (head === first ? 0 : 1)];
                view.scrollTop = row.offsetTop - this.restore.offset;
                this.restore = null;
            }
        } else if (this.follow) {
            view.scrollTop = view.scrollHeight;
        } else {
            // Choose the closest surviving keyed row. A fast scrollbar jump may have no overlap.
            let distance = Infinity;
            let delta = 0;
            let index = this.previousStart;
            const moving = this.local && wasVirtual && this.virtual && this.previousCount === this.dataset.count;
            for (const [row, y] of this.positions) {
                // Off-window rows can be rebound to other messages in the same DOM nodes.
                const oldIndex = index++;
                if (moving && (oldIndex < before || oldIndex >= +this.dataset.end)) continue;
                if (row.parentElement === this && Math.abs(y - top) < distance) {
                    distance = Math.abs(y - top);
                    delta = row.offsetTop - y;
                }
            }
            if (delta || top !== view.scrollTop) view.scrollTop = top + delta;
        }

        this.previousStart = before;
        this.previousCount = this.dataset.count;
        this.positions.clear();
        if (head) {
            this.positions.set(head, head.offsetTop);
            if (this.virtual) {
                this.firstTop = head.offsetTop;
                this.lastBottom = tail.offsetTop + tail.offsetHeight;
            }
            // Short lists can transition to a window. Do not retain all nodes for full-list templates.
            if (this.virtual || +this.dataset.count <= 192) {
                for (let row = head.nextElementSibling; row; row = row.nextElementSibling) {
                    this.positions.set(row, row.offsetTop);
                }
            }
        }
        this.bottom = view.scrollHeight - view.clientHeight;
        if (this.refocus && this.contains(this.refocus) && this.ownerDocument.activeElement === this.ownerDocument.body) {
            this.refocus.focus({ preventScroll: true });
        }
        this.refocus = null;
        this.onScroll();
    }
}

if (!customElements.get('skopka-chat-feed')) {
    customElements.define('skopka-chat-feed', ChatFeed);
}

export function attachWindow(feed, owner, local) {
    if (!feed?.isConnected) return;
    feed.owner = owner;
    feed.local = local;
    feed.align();
}
