import { CircleCheck, Files, FolderOpen, LoaderCircle, TriangleAlert, type LucideIcon } from "lucide-react";

export type StatusIconComponent = LucideIcon;

/** State and object glyphs (UX modernization P0, A8): the Documents feature's direct imports moved here unchanged; add here, never at a call site. */
export const StatusIcons = {
  success: CircleCheck,
  warning: TriangleAlert,
  busy: LoaderCircle,
  folder: FolderOpen,
  documents: Files,
} as const satisfies Record<string, StatusIconComponent>;
