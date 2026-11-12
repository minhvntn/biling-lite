import { useCallback, useEffect, useState } from 'react';

interface BeforeInstallPromptEvent extends Event {
  readonly platforms: string[];
  readonly userChoice: Promise<{
    outcome: 'accepted' | 'dismissed';
    platform: string;
  }>;
  prompt(): Promise<void>;
}

let deferredPrompt: BeforeInstallPromptEvent | null = null;
let installedFlag = false;
let initialized = false;
const listeners = new Set<() => void>();

function notifyListeners() {
  listeners.forEach((cb) => cb());
}

function checkStandaloneMode(): boolean {
  if (typeof window === 'undefined') return false;
  const matchStandalone =
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(display-mode: standalone)').matches;
  const navigatorStandalone = Boolean(
    (window.navigator as Navigator & { standalone?: boolean }).standalone,
  );
  return matchStandalone || navigatorStandalone;
}

/**
 * Registers global PWA install listeners once so `beforeinstallprompt` is captured
 * even before the user visits the Settings tab.
 */
export function initPwaInstallListener(): void {
  if (initialized || typeof window === 'undefined') return;
  initialized = true;
  installedFlag = checkStandaloneMode();

  window.addEventListener('beforeinstallprompt', (e: Event) => {
    e.preventDefault();
    deferredPrompt = e as BeforeInstallPromptEvent;
    notifyListeners();
  });

  window.addEventListener('appinstalled', () => {
    deferredPrompt = null;
    installedFlag = true;
    notifyListeners();
  });
}

export function usePwaInstall() {
  const [, forceUpdate] = useState(0);

  useEffect(() => {
    initPwaInstallListener();
    const update = () => forceUpdate((n) => n + 1);
    listeners.add(update);
    return () => {
      listeners.delete(update);
    };
  }, []);

  const installApp = useCallback(async (): Promise<'accepted' | 'dismissed' | 'unavailable'> => {
    if (!deferredPrompt) return 'unavailable';
    const promptEvent = deferredPrompt;
    deferredPrompt = null;
    notifyListeners();

    await promptEvent.prompt();
    const { outcome } = await promptEvent.userChoice;
    if (outcome === 'accepted') {
      installedFlag = true;
    }
    notifyListeners();
    return outcome;
  }, []);

  const isIos =
    typeof navigator !== 'undefined' &&
    /iphone|ipad|ipod/i.test(navigator.userAgent);
  const isSecureContext =
    typeof window !== 'undefined' ? window.isSecureContext : true;

  return {
    canInstall: deferredPrompt !== null,
    isInstalled: installedFlag || checkStandaloneMode(),
    isIos,
    isSecureContext,
    installApp,
  };
}

