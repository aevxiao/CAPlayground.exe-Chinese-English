"use client";

import { useI18n } from "@/lib/i18n";
import { cn } from "@/lib/utils";

type LanguageToggleProps = {
  compact?: boolean;
  className?: string;
};

export function LanguageToggle({ compact = false, className }: LanguageToggleProps) {
  const { language, setLanguage } = useI18n();

  return (
    <div
      role="group"
      aria-label={language === "zh" ? "语言" : "Language"}
      translate="no"
      className={cn(
        "inline-flex shrink-0 items-center rounded-md border border-border bg-background/70 p-0.5",
        className
      )}
    >
      <button
        type="button"
        aria-pressed={language === "zh"}
        title={language === "zh" ? "切换到中文" : "Switch to Chinese"}
        onClick={() => setLanguage("zh")}
        className={cn(
          "rounded-[4px] font-medium transition-colors",
          compact ? "px-1.5 py-0.5 text-[11px] leading-4" : "px-2 py-1 text-xs",
          language === "zh"
            ? "bg-accent text-accent-foreground"
            : "text-muted-foreground hover:text-foreground"
        )}
      >
        中文
      </button>
      <button
        type="button"
        aria-pressed={language === "en"}
        title={language === "zh" ? "切换到英文" : "Switch to English"}
        onClick={() => setLanguage("en")}
        className={cn(
          "rounded-[4px] font-medium transition-colors",
          compact ? "px-1.5 py-0.5 text-[11px] leading-4" : "px-2 py-1 text-xs",
          language === "en"
            ? "bg-accent text-accent-foreground"
            : "text-muted-foreground hover:text-foreground"
        )}
      >
        EN
      </button>
    </div>
  );
}
