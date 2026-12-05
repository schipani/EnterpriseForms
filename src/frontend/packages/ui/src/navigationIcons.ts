import { Accessibility, Building2, CalendarDays, ChevronDown, ChevronRight, ClipboardCheck, Clock, Globe, Hash, ListChecks, Map, MapPin, LayoutDashboard, Languages, LockKeyhole, Paintbrush, Palette, ShieldCheck, ShieldUser, Users, UsersRound, UserRound, CircleUserRound, Menu, type LucideIcon } from "lucide-react";

export type NavigationIconComponent = LucideIcon;

/**
 * Icons of the Organization administration navigation (group headings and items), from the same Lucide library as the action
 * icons. Add an entry here rather than importing an icon in a feature. The keys are the Lucide icon names in camel case.
 */
export const NavigationIcons = {
  building2: Building2,
  layoutDashboard: LayoutDashboard,
  users: Users,
  usersRound: UsersRound,
  palette: Palette,
  paintbrush: Paintbrush,
  globe: Globe,
  languages: Languages,
  accessibility: Accessibility,
  shieldCheck: ShieldCheck,
  lockKeyhole: LockKeyhole,
  shieldUser: ShieldUser,
  clipboardCheck: ClipboardCheck,
  userRound: UserRound,
  circleUserRound: CircleUserRound,
  /** The compact header's menu button. */
  menu: Menu,
  /** Expandable navigation items (BL-UX-02): the chevron shows whether a sub list is open. */
  chevronDown: ChevronDown,
  chevronRight: ChevronRight,
  /** Catalogue types of Catalogues and Availability. */
  map: Map,
  mapPin: MapPin,
  clock: Clock,
  calendarDays: CalendarDays,
  hash: Hash,
  listChecks: ListChecks,
} as const satisfies Record<string, NavigationIconComponent>;
