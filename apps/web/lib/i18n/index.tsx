"use client";

import * as React from "react";
import { UI_DICTIONARY, UI_PATTERN_RULES } from "./dictionary";

export type Language = "zh" | "en";

type TranslationVars = Record<string, string | number>;

type LanguageContextValue = {
  language: Language;
  setLanguage: (language: Language) => void;
  toggleLanguage: () => void;
  t: (text: string, vars?: TranslationVars) => string;
};

type TextMark = {
  original: string;
  applied: string;
};

const STORAGE_KEY = "caplayground-language";
const DEFAULT_LANGUAGE: Language = "zh";
const TRANSLATABLE_ATTRIBUTES = ["placeholder", "title", "aria-label", "aria-placeholder", "alt"] as const;
const ATTRIBUTE_SELECTOR = TRANSLATABLE_ATTRIBUTES.map((name) => `[${name}]`).join(",");
const SKIP_SELECTOR =
  'script, style, noscript, code, pre, textarea, [contenteditable="true"], [contenteditable=""], [data-i18n-skip], [translate="no"]';
const LATIN_PATTERN = /[A-Za-z]/;

const LanguageContext = React.createContext<LanguageContextValue | null>(null);

function normalizePhrase(value: string): string {
  return value.replace(/\s+/g, " ").trim();
}

function getSurroundingWhitespace(value: string): { leading: string; trailing: string } {
  const leadingMatch = /^\s*/.exec(value);
  const trailingMatch = /\s*$/.exec(value);
  return {
    leading: leadingMatch ? leadingMatch[0] : "",
    trailing: trailingMatch ? trailingMatch[0] : "",
  };
}

const normalizedDictionary = new Map<string, string>();
for (const [key, value] of Object.entries(UI_DICTIONARY)) {
  normalizedDictionary.set(normalizePhrase(key), value);
}

function lookupChinese(normalized: string): string | undefined {
  const exact = normalizedDictionary.get(normalized);
  if (exact !== undefined) {
    return exact;
  }
  for (const [pattern, replacement] of UI_PATTERN_RULES) {
    pattern.lastIndex = 0;
    if (pattern.test(normalized)) {
      pattern.lastIndex = 0;
      return normalized.replace(pattern, replacement);
    }
  }
  return undefined;
}

function interpolate(template: string, vars?: TranslationVars): string {
  if (!vars) {
    return template;
  }
  return template.replace(/\{(\w+)\}/g, (match, name: string) => {
    const value = vars[name];
    return value === undefined ? match : String(value);
  });
}

/**
 * Translates a plain English phrase for the Chinese UI. The English source is
 * kept intact around the phrase so inline spacing is never lost.
 */
export function translateToChinese(raw: string): string {
  const normalized = normalizePhrase(raw);
  if (!normalized || !LATIN_PATTERN.test(normalized)) {
    return raw;
  }

  const translated = lookupChinese(normalized);
  if (translated === undefined) {
    return raw;
  }

  const { leading, trailing } = getSurroundingWhitespace(raw);
  return leading + translated + trailing;
}

export function translateTextForLanguage(raw: string, language: Language, vars?: TranslationVars): string {
  if (language === "en") {
    return interpolate(raw, vars);
  }
  const translated = translateToChinese(raw);
  return interpolate(translated, vars);
}

function shouldSkipElement(element: Element | null): boolean {
  if (!element) {
    return true;
  }
  try {
    return Boolean(element.closest(SKIP_SELECTOR));
  } catch {
    return false;
  }
}

type PendingAttribute = {
  element: Element;
  names: Set<string>;
};

class DomTranslationEngine {
  private observer: MutationObserver | null = null;
  private readonly getLanguage: () => Language;
  private readonly textMarks = new WeakMap<Text, TextMark>();
  private readonly attributeMarks = new WeakMap<Element, Map<string, TextMark>>();
  private titleMark: TextMark | null = null;
  private pendingText = new Set<Text>();
  private pendingRoots = new Set<Node>();
  private pendingAttributes = new Map<Element, Set<string>>();
  private flushScheduled = false;
  private hydrationRetryTimer: number | null = null;
  private hydrationRetryAttempts = 0;
  private detectedUnhydratedUi = false;

  constructor(getLanguage: () => Language) {
    this.getLanguage = getLanguage;
  }

  start(): void {
    if (this.observer || typeof document === "undefined") {
      return;
    }
    this.observer = new MutationObserver(this.handleMutations);
    this.observer.observe(document.documentElement, {
      childList: true,
      subtree: true,
      characterData: true,
      attributes: true,
      attributeFilter: [...TRANSLATABLE_ATTRIBUTES],
    });
  }

  stop(): void {
    if (this.observer) {
      this.observer.disconnect();
      this.observer = null;
    }
    if (this.hydrationRetryTimer !== null) {
      window.clearTimeout(this.hydrationRetryTimer);
      this.hydrationRetryTimer = null;
    }
    this.pendingText.clear();
    this.pendingRoots.clear();
    this.pendingAttributes.clear();
  }

  applyLanguage(language: Language): void {
    if (typeof document === "undefined") {
      return;
    }

    this.cancelHydrationRetry();
    this.hydrationRetryAttempts = 0;
    this.detectedUnhydratedUi = false;

    this.applyTitle(language);
    if (!document.body) {
      return;
    }

    this.applySubtree(document.body, language);
    this.pendingText.clear();
    this.pendingRoots.clear();
    this.pendingAttributes.clear();

    if (language === "en") {
      this.titleMark = null;
      return;
    }

    if (this.detectedUnhydratedUi) {
      this.scheduleHydrationRetry();
    }
  }

  /**
   * React attaches internal fiber/props fields to DOM elements while hydrating
   * server-rendered markup. Translating a node before that happens would make
   * React's hydration comparison see different text than it rendered on the
   * server, so skip those nodes until React has claimed them.
   */
  private isReactHydrated(element: Element): boolean {
    const record = element as unknown as Record<string, unknown>;
    for (const key of Object.keys(record)) {
      if (key.startsWith("__reactFiber$") || key.startsWith("__reactProps$")) {
        return true;
      }
    }
    return false;
  }

  private cancelHydrationRetry(): void {
    if (this.hydrationRetryTimer !== null && typeof window !== "undefined") {
      window.clearTimeout(this.hydrationRetryTimer);
      this.hydrationRetryTimer = null;
    }
  }

  private scheduleHydrationRetry(): void {
    if (this.hydrationRetryTimer !== null || typeof window === "undefined") {
      return;
    }
    if (this.getLanguage() !== "zh" || this.hydrationRetryAttempts >= 120) {
      return;
    }
    const delay = this.hydrationRetryAttempts === 0 ? 60 : 100;
    this.hydrationRetryTimer = window.setTimeout(() => {
      this.hydrationRetryTimer = null;
      const language = this.getLanguage();
      if (language !== "zh" || !document.body) {
        return;
      }
      this.hydrationRetryAttempts++;
      this.detectedUnhydratedUi = false;
      this.applySubtree(document.body, language);
      if (this.detectedUnhydratedUi) {
        this.scheduleHydrationRetry();
      }
    }, delay);
  }

  private handleMutations = (mutations: MutationRecord[]): void => {
    for (const mutation of mutations) {
      if (mutation.type === "childList") {
        mutation.addedNodes.forEach((node) => {
          if (node.nodeType === Node.TEXT_NODE || node.nodeType === Node.ELEMENT_NODE) {
            this.pendingRoots.add(node);
          }
        });
      } else if (mutation.type === "characterData") {
        if (mutation.target.nodeType === Node.TEXT_NODE) {
          this.pendingText.add(mutation.target as Text);
        }
      } else if (mutation.type === "attributes" && mutation.attributeName) {
        const attributeTarget = mutation.target as Element;
        const names = this.pendingAttributes.get(attributeTarget);
        if (names) {
          names.add(mutation.attributeName);
        } else {
          this.pendingAttributes.set(attributeTarget, new Set([mutation.attributeName]));
        }
      }
    }

    this.scheduleFlush();
  };

  private scheduleFlush(): void {
    if (this.flushScheduled) {
      return;
    }
    this.flushScheduled = true;
    const run = () => {
      this.flushScheduled = false;
      this.flush();
    };
    if (typeof window !== "undefined" && typeof window.requestAnimationFrame === "function") {
      window.requestAnimationFrame(run);
    } else {
      setTimeout(run, 16);
    }
  }

  private flush(): void {
    const language = this.getLanguage();
    this.applyTitle(language);

    const pendingText = Array.from(this.pendingText);
    this.pendingText.clear();
    for (const node of pendingText) {
      this.applyTextNode(node, language);
    }

    const pendingRoots = Array.from(this.pendingRoots);
    this.pendingRoots.clear();
    for (const root of pendingRoots) {
      this.applySubtree(root, language);
    }

    const pendingAttributes = Array.from(this.pendingAttributes.entries());
    this.pendingAttributes.clear();
    for (const [element, names] of pendingAttributes) {
      for (const name of names) {
        this.applyAttribute(element, name, language);
      }
    }

    if (language === "zh" && this.detectedUnhydratedUi) {
      this.scheduleHydrationRetry();
    }
  }

  private applySubtree(root: Node, language: Language): void {
    if (typeof document === "undefined") {
      return;
    }

    if (root.nodeType === Node.TEXT_NODE) {
      this.applyTextNode(root as Text, language);
      return;
    }
    if (root.nodeType !== Node.ELEMENT_NODE) {
      return;
    }

    const element = root as Element;
    if (!element.isConnected) {
      return;
    }
    if (element.closest(SKIP_SELECTOR)) {
      return;
    }

    this.applyElementAttributes(element, language);
    element.querySelectorAll(ATTRIBUTE_SELECTOR).forEach((child) => {
      this.applyElementAttributes(child, language);
    });

    const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
    let node = walker.nextNode();
    while (node) {
      this.applyTextNode(node as Text, language);
      node = walker.nextNode();
    }
  }

  private applyTextNode(node: Text, language: Language): void {
    if (!node.isConnected) {
      return;
    }
    const parent = node.parentElement;
    if (!parent || shouldSkipElement(parent)) {
      return;
    }

    if (language === "zh" && !this.isReactHydrated(parent)) {
      this.detectedUnhydratedUi = true;
      return;
    }

    const raw = node.nodeValue || "";
    const existingMark = this.textMarks.get(node);

    if (language === "en") {
      if (existingMark) {
        if (raw === existingMark.applied) {
          node.nodeValue = existingMark.original;
        }
        this.textMarks.delete(node);
      }
      return;
    }

    if (existingMark && raw === existingMark.applied) {
      return;
    }

    const translated = translateToChinese(raw);
    if (translated === raw) {
      if (existingMark) {
        this.textMarks.delete(node);
      }
      return;
    }

    node.nodeValue = translated;
    this.textMarks.set(node, { original: raw, applied: translated });
  }

  private applyElementAttributes(element: Element, language: Language): void {
    for (const name of TRANSLATABLE_ATTRIBUTES) {
      if (element.hasAttribute(name)) {
        this.applyAttribute(element, name, language);
      }
    }
  }

  private applyAttribute(element: Element, name: string, language: Language): void {
    if (!element.isConnected) {
      return;
    }
    if (shouldSkipElement(element)) {
      return;
    }
    if (language === "zh" && !this.isReactHydrated(element)) {
      this.detectedUnhydratedUi = true;
      return;
    }

    const raw = element.getAttribute(name);
    if (raw === null) {
      return;
    }

    let marks = this.attributeMarks.get(element);
    const existingMark = marks ? marks.get(name) : undefined;

    if (language === "en") {
      if (existingMark) {
        if (raw === existingMark.applied) {
          element.setAttribute(name, existingMark.original);
        }
        if (marks) {
          marks.delete(name);
          if (marks.size === 0) {
            this.attributeMarks.delete(element);
          }
        }
      }
      return;
    }

    if (existingMark && raw === existingMark.applied) {
      return;
    }

    const normalized = normalizePhrase(raw);
    const translated = normalized ? lookupChinese(normalized) : undefined;
    if (translated === undefined) {
      if (marks) {
        marks.delete(name);
        if (marks.size === 0) {
          this.attributeMarks.delete(element);
        }
      }
      return;
    }

    element.setAttribute(name, translated);
    if (!marks) {
      marks = new Map<string, TextMark>();
      this.attributeMarks.set(element, marks);
    }
    marks.set(name, { original: raw, applied: translated });
  }

  private applyTitle(language: Language): void {
    if (typeof document === "undefined") {
      return;
    }

    const raw = document.title;

    if (language === "en") {
      if (this.titleMark) {
        if (raw === this.titleMark.applied) {
          document.title = this.titleMark.original;
        }
        this.titleMark = null;
      }
      return;
    }

    if (this.titleMark && raw === this.titleMark.applied) {
      return;
    }

    const translated = translateToChinese(raw);
    if (translated === raw) {
      this.titleMark = null;
      return;
    }

    document.title = translated;
    this.titleMark = { original: raw, applied: translated };
  }
}

function applyDocumentLanguage(language: Language): void {
  if (typeof document === "undefined") {
    return;
  }
  document.documentElement.lang = language === "zh" ? "zh-CN" : "en";
  document.documentElement.dataset.lang = language;
}

function readStoredLanguage(): Language {
  if (typeof window === "undefined") {
    return DEFAULT_LANGUAGE;
  }
  try {
    const stored = window.localStorage.getItem(STORAGE_KEY);
    if (stored === "zh" || stored === "en") {
      return stored;
    }
  } catch {
  }
  return DEFAULT_LANGUAGE;
}

export function LanguageProvider({ children }: { children: React.ReactNode }) {
  const [language, setLanguageState] = React.useState<Language>(DEFAULT_LANGUAGE);
  const languageRef = React.useRef<Language>(DEFAULT_LANGUAGE);
  const engineRef = React.useRef<DomTranslationEngine | null>(null);

  React.useEffect(() => {
    const initialLanguage = readStoredLanguage();
    languageRef.current = initialLanguage;
    applyDocumentLanguage(initialLanguage);

    const engine = new DomTranslationEngine(() => languageRef.current);
    engineRef.current = engine;
    engine.start();
    engine.applyLanguage(initialLanguage);

    if (initialLanguage !== DEFAULT_LANGUAGE) {
      setLanguageState(initialLanguage);
    }

    const originalConfirm = window.confirm;
    const originalAlert = window.alert;
    const translateNativeMessage = (message: unknown): string => {
      const text = typeof message === "string" ? message : String(message ?? "");
      return translateTextForLanguage(text, languageRef.current);
    };

    window.confirm = (message?: string): boolean => originalConfirm.call(window, translateNativeMessage(message));
    window.alert = (message?: unknown): void => originalAlert.call(window, translateNativeMessage(message));

    return () => {
      engine.stop();
      engineRef.current = null;
      window.confirm = originalConfirm;
      window.alert = originalAlert;
    };
  }, []);

  const setLanguage = React.useCallback((next: Language) => {
    if (next !== "zh" && next !== "en") {
      return;
    }
    if (languageRef.current === next) {
      return;
    }

    languageRef.current = next;
    setLanguageState(next);
    try {
      window.localStorage.setItem(STORAGE_KEY, next);
    } catch {
    }
    applyDocumentLanguage(next);
    engineRef.current?.applyLanguage(next);
  }, []);

  const toggleLanguage = React.useCallback(() => {
    setLanguage(languageRef.current === "zh" ? "en" : "zh");
  }, [setLanguage]);

  const t = React.useCallback(
    (text: string, vars?: TranslationVars): string => {
      return translateTextForLanguage(text, language, vars);
    },
    [language]
  );

  const value = React.useMemo<LanguageContextValue>(
    () => ({ language, setLanguage, toggleLanguage, t }),
    [language, setLanguage, toggleLanguage, t]
  );

  return <LanguageContext.Provider value={value}>{children}</LanguageContext.Provider>;
}

export function useI18n(): LanguageContextValue {
  const context = React.useContext(LanguageContext);
  if (!context) {
    throw new Error("useI18n must be used inside a LanguageProvider");
  }
  return context;
}

export function useOptionalI18n(): LanguageContextValue | null {
  return React.useContext(LanguageContext);
}
