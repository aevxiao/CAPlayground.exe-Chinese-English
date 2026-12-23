import { ZH_PR } from "./zh-pr";
import { ZH_COMMON } from "./zh-common";
import { ZH_PROJECTS } from "./zh-projects";
import { ZH_EDITOR } from "./zh-editor";
import { ZH_INSPECTOR } from "./zh-inspector";
import { ZH_PAGES } from "./zh-pages";
import { ZH_LEGAL } from "./zh-legal";
import { ZH_ACCOUNT } from "./zh-account";
import { ZH_PATTERN_RULES } from "./zh-patterns";

// Later entries intentionally override earlier ones: the generated base is
// corrected and extended by the hand-maintained locale dictionaries.
export const UI_DICTIONARY: Record<string, string> = {
  ...ZH_PR,
  ...ZH_COMMON,
  ...ZH_PROJECTS,
  ...ZH_EDITOR,
  ...ZH_INSPECTOR,
  ...ZH_PAGES,
  ...ZH_LEGAL,
  ...ZH_ACCOUNT,
};

export const UI_PATTERN_RULES = ZH_PATTERN_RULES;
