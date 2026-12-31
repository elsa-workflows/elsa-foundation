import { lazy, useState, type ComponentProps, type ComponentType } from "react";

export interface Preloadable {
  /** Loads the code now. A failed load is tried again when the component is shown. */
  preload(): Promise<void>;
}

// The constraint of React.lazy itself: `unknown` or `never` props refuse ordinary components.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type AnyComponent = ComponentType<any>;

export type LazyComponent<T extends AnyComponent> = T & Preloadable;

/**
 * `React.lazy` for a dialog or screen that loads before the user opens it (see `preloadWhenIdle`).
 *
 * `React.lazy` shows the `Suspense` fallback the first time even when the code is already there, and React then keeps
 * the fallback on screen for 300 ms. This component renders at once when its code has been preloaded.
 */
export function lazyComponent<T extends AnyComponent>(load: () => Promise<{ default: T }>): LazyComponent<T> {
  let loaded: T | undefined;
  const loadContent = async () => {
    const module = await load();
    loaded = module.default;
    return module;
  };
  const Pending = lazy(loadContent);

  function Lazy(props: ComponentProps<T>) {
    // Chosen once: another component type would mount the content again.
    const [Content] = useState<AnyComponent>(() => loaded ?? Pending);
    return <Content {...props} />;
  }

  return Object.assign(Lazy as unknown as T, {
    preload: async () => { if (!loaded) await loadContent().catch(() => undefined); }
  });
}

/** Loads the code of what the user can open next, one after the other, whenever the browser is not busy rendering. */
export function preloadWhenIdle(...components: Preloadable[]): void {
  void (async () => {
    for (const component of components) {
      await browserIdle();
      await component.preload();
    }
  })();
}

function browserIdle() {
  // Safari has no requestIdleCallback.
  return new Promise<void>(resolve => {
    if (typeof requestIdleCallback === "function") requestIdleCallback(() => resolve());
    else setTimeout(resolve, 200);
  });
}
