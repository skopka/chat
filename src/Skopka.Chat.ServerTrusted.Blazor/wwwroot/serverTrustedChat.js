// Scrolling is optional and must never prevent document visibility tracking.
import('./chatTimeline.js').catch(() => { });

export function isVisible() {
    return document.visibilityState === 'visible';
}

export function observeVisibility(dotNetRef) {
    let disposed = false;
    const handler = () => {
        if (disposed) {
            return;
        }

        dotNetRef.invokeMethodAsync('OnVisibilityChanged', document.visibilityState === 'visible').catch(() => { });
    };

    document.addEventListener('visibilitychange', handler);
    return {
        dispose() {
            disposed = true;
            document.removeEventListener('visibilitychange', handler);
        },
    };
}
