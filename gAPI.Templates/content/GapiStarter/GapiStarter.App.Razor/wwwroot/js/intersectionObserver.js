(() => {
    const observers = new Map();
    const observer = {
        register(dotnet, id) {
            const element = document.getElementById(id);
            if (!element || observers.get(id)?.element === element) return;
            this.unregister(id);
            const entry = { element, busy: false, recheck: false, visible: false };
            entry.observer = new IntersectionObserver(items => {
                entry.visible = items.some(item => item.isIntersecting);
                if (entry.visible) this.ensureVisible(dotnet, id);
            });
            observers.set(id, entry);
            entry.observer.observe(element);
        },
        unregister(id) {
            observers.get(id)?.observer.disconnect();
            observers.delete(id);
        },
        async ensureVisible(dotnet, id) {
            const entry = observers.get(id);
            if (!entry || !entry.visible || !entry.element.isConnected) return;
            if (entry.busy) { entry.recheck = true; return; }
            entry.busy = true;
            try {
                await dotnet.invokeMethodAsync("OnIntersect");
            } catch {
                // A page may be disposed while the intersection callback is pending.
            } finally {
                entry.busy = false;
            }
        }
    };
    window.intersectionObserver = observer;
})();
