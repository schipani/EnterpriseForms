import type { FieldDefinitionResponse, GroupDefinitionResponse, StrengthenFieldProtectionRequest, VersionBehavior } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { DesignerCanvas, GRID_OPERATION_LABEL, addEmptyRow, appendRow, carryEmptyRows, columnSlotFor, droppedPositions, duplicateSection, elementKey, emptyCells, emptyRowsSignature, findElement, findOptionFilterCycle, findRuleCycle, insertSection, locateField, moveSection, newSectionKey, nextEmptyCell, placeAtCell, placedIds, planGridOperation, refusalMessage, removeFromGrid, sectionGrid, selectionAfter, setSectionRepeat, updateElement, type CrossScopeMoveRequest, type DesignerSelection, type GridOperation, type GridOperationPlan } from "@enterpriseforms/form-designer";
import { ConditionSummary, FormRenderer, emptyLayout, sourceLanguageOf, initialValues, serializeLayout, tryParseLayout, type Breakpoint, type FieldElement, type FormLayout, type RendererField } from "@enterpriseforms/form-renderer";
import { langAttributes } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Card, DataTable, Dialog, FieldLayoutProvider, LoadingBlock, menuContentClass, menuItemClass, RowActions, Select, SideNavTabs, StatusMessage, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import * as DropdownMenu from "@radix-ui/react-dropdown-menu";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useBlocker, useParams } from "@tanstack/react-router";
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { FORM_NAME_SLOT, FormName, childFormNameSource, formNameText } from "../../form-catalog";
import { ErrorPanel } from "../../support";
import { AddFieldDialog, codeLabel, fieldTypeLabel, toKey, type PlainTextKey } from "../components/AddFieldDialog";
import { AuthorityRegistrationNotice, authorityRegistrationKey } from "../components/AuthorityRegistrationNotice";
import { DesignerInspector, newElementFor, type DesignerInspectorProps, type PlacementTarget } from "../components/DesignerInspector";
import { EditFieldDialog, fieldLifecycleLabel, type FieldEditSubmission } from "../components/EditFieldDialog";
import { fieldLifecycleTone } from "../lifecycle/FieldLifecycleSection";
import { FieldConfigModal } from "../components/FieldConfigModal";
import { OptionListsDialog } from "../components/OptionListsDialog";
import { FieldConceptsDialog } from "../fieldConcepts/FieldConceptsDialog";
import { useText as useConceptText } from "../fieldConcepts/i18n";
import { FormRecordSecurityPolicyCard } from "../../sharing";
import { FormAccessPanel } from "../components/FormAccessPanel";
import { GridOperationDialog } from "../components/GridOperationDialog";
import { RemoveSectionDialog } from "../components/RemoveSectionDialog";
import { RenameFormDialog, type RenameFormTarget } from "../components/RenameFormDialog";
import { VersionBehaviorDialog, isVersionBehavior, versionBehaviorCopy, type VersionBehaviorTarget } from "../components/VersionBehaviorDialog";
import { PublishGateNote, PublishReview, publishGate, usePublishImpact } from "../components/PublishReview";
import { VersionComparePanel } from "../components/VersionComparePanel";
import { useText, type DesignerPageText } from "../i18n";
import { useText as useNestingText } from "../nesting/i18n";

type View = "design" | "fields" | "rules" | "preview" | "versions" | "settings" | "access" | "relationships";

/** Most sections a layout may hold (the server enforces the same limit). */
const MAX_SECTIONS = 50;

/** Catalog keys of field classification codes; an unknown code is shown as is. */
const CLASSIFICATION_KEY: Readonly<Record<string, PlainTextKey>> = {
  Public: "designer.fields.classification.Public",
  Internal: "designer.fields.classification.Internal",
  Confidential: "designer.fields.classification.Confidential",
  Restricted: "designer.fields.classification.Restricted",
};

/** Catalog keys of relationship lifecycle codes; an unknown code is shown as is. */
const RELATIONSHIP_LIFECYCLE_KEY: Readonly<Record<string, PlainTextKey>> = {
  Active: "designer.relationships.lifecycle.Active",
  Archived: "designer.relationships.lifecycle.Archived",
  Retired: "designer.relationships.lifecycle.Retired",
};

/**
 * PG-029 Form Designer (C1 designer rebuild, docs/ui/c1-designer-rebuild): a left designer navigation, a centre
 * toolbar + canvas of titled sections with compact field previews, and a persistent right inspector. "+ Add Section"
 * creates a titled section (an existing layout-v2 `section`, not a line-break flag); "+ Add Row" adds an empty,
 * full-width cell at the end of the currently selected section so the next field placed there starts a fresh row
 * (usability corrections round: the old "+ Add Row" button actually created a section, which was wrong). Fields are
 * placed into exact cells, moved between sections and edited in the inspector. Save draft uses the draft revision
 * CAS, Publish the draft + current version CAS; the server validates every layout again and published versions stay
 * immutable.
 */
export function DesignerPage() {
  useFormatter();
  const t = useText();
  const session = useSession();
  const { formDefinitionId } = useParams({ from: "/app/forms/$formDefinitionId/design" });
  const api = useApi();
  const queryClient = useQueryClient();
  const detail = useQuery({ queryKey: ["forms", formDefinitionId], queryFn: () => api.forms.get(formDefinitionId).then((r) => r.result) });
  const forms = useQuery({ queryKey: ["forms"], queryFn: () => api.forms.list().then((r) => r.result) });
  const versions = useQuery({ queryKey: ["forms", formDefinitionId, "versions"], queryFn: () => api.forms.versions(formDefinitionId).then((r) => r.result) });

  const [layout, setLayout] = useState<FormLayout | null>(null);
  const [baseJson, setBaseJson] = useState<string>("");
  const [parseError, setParseError] = useState<string | null>(null);
  // Undo/redo over the draft layout: `setLayoutTracked` is the single mutation path for the canvas and inspector, so
  // every layout change — sections, placements, moves, spans, labels and validation — is undoable. FD-01: the identity of a
  // designer state includes its designer-only empty rows ("+ Add Row", "Clear row"), which are kept on the layout objects
  // themselves (never serialized), so snapshots restore them exactly and adding an empty row is undoable too.
  const undoStack = useRef<FormLayout[]>([]);
  const redoStack = useRef<FormLayout[]>([]);
  const [, setHistoryTick] = useState(0);
  const setLayoutTracked = useCallback((next: FormLayout | ((current: FormLayout | null) => FormLayout | null)) => {
    setLayout((current) => {
      const resolved = typeof next === "function" ? (next as (c: FormLayout | null) => FormLayout | null)(current) : next;
      // The `undoStack.current.at(-1) !== current` guard keeps one entry per change when React invokes this updater twice
      // (StrictMode in development): the second invocation would otherwise push the same snapshot again, so one Undo
      // click appeared to do nothing.
      if (current && resolved && undoStack.current.at(-1) !== current && (serializeLayout(resolved) !== serializeLayout(current) || emptyRowsSignature(resolved) !== emptyRowsSignature(current))) {
        undoStack.current = [...undoStack.current, current].slice(-100);
        redoStack.current = [];
        setHistoryTick((tick) => tick + 1);
      }
      return resolved;
    });
  }, []);
  const undo = () => {
    const previous = undoStack.current.at(-1);
    if (!previous || !layout) {
      return;
    }
    undoStack.current = undoStack.current.slice(0, -1);
    redoStack.current = [...redoStack.current, layout];
    setLayout(previous);
    setHistoryTick((tick) => tick + 1);
    announce(t("designer.notice.undone"));
  };
  const redo = () => {
    const next = redoStack.current.at(-1);
    if (!next || !layout) {
      return;
    }
    redoStack.current = redoStack.current.slice(0, -1);
    undoStack.current = [...undoStack.current, layout];
    setLayout(next);
    setHistoryTick((tick) => tick + 1);
    announce(t("designer.notice.redone"));
  };

  const [view, setView] = useState<View>("design");
  const [selection, setSelection] = useState<DesignerSelection>(null);
  // FD-01 row management: Clear/Delete row or column awaiting confirmation (only when it would remove fields).
  const [gridOperation, setGridOperation] = useState<Extract<GridOperationPlan, { ok: true }> | null>(null);
  const [collapsed, setCollapsed] = useState<Set<string>>(() => readCollapsed(formDefinitionId));
  const [renamingSectionKey, setRenamingSectionKey] = useState<string | null>(null);
  const [pane, setPane] = useState<"canvas" | "properties">("canvas");
  const [removeSectionIndex, setRemoveSectionIndex] = useState<number | null>(null);
  const [createAt, setCreateAt] = useState<{ kind: "field" | "documents"; target: PlacementTarget | null } | null>(null);
  const [editFieldId, setEditFieldId] = useState<string | null>(null);
  const [optionListsOpen, setOptionListsOpen] = useState(false);
  // Phase C16: organization search concepts (list, rename, retire/reactivate; the server requires the organization design permission).
  const [conceptsOpen, setConceptsOpen] = useState(false);
  const conceptText = useConceptText();
  // Phase C3 designer UX refinement: the quick inspector has no tabs of its own any more; "Configure Field" and the
  // Rules overview both open the full workspace in FieldConfigModal, landing on the tab named here.
  const [configTarget, setConfigTarget] = useState<{ key: string; tab: string } | null>(null);
  const [publishOpen, setPublishOpen] = useState(false);
  const [changeReason, setChangeReason] = useState("");
  const [relationshipOpen, setRelationshipOpen] = useState(false);
  const [childFormId, setChildFormId] = useState<string | undefined>(undefined);
  const [relationshipName, setRelationshipName] = useState("");
  const [maxChildren, setMaxChildren] = useState("50");
  const [announcement, setAnnouncement] = useState("");
  const [notice, setNotice] = useState<string | null>(null);
  // FD-01: set when a save did not keep explicit column positions (cleared by the next complete save).
  // The number of fields whose column positions the server dropped; the sentence is rendered at display time (follows the language).
  const [positionsWarning, setPositionsWarning] = useState<number | null>(null);
  const [renameTarget, setRenameTarget] = useState<RenameFormTarget | null>(null);
  const [renamedNotice, setRenamedNotice] = useState<string | null>(null);
  // Phase C9: the form's version behaviour (which published layout records are shown and edited with).
  const [behaviorTarget, setBehaviorTarget] = useState<VersionBehaviorTarget | null>(null);
  // The behaviour code is kept (not its text) so the notice follows the interface language.
  const [behaviorNotice, setBehaviorNotice] = useState<VersionBehavior | null>(null);
  const announce = useCallback((message: string) => setAnnouncement((current) => (current === message ? `${message} ` : message)), []);

  const resetHistory = () => {
    undoStack.current = [];
    redoStack.current = [];
  };

  useEffect(() => {
    if (!detail.data || layout) {
      return;
    }
    resetHistory();
    const source = detail.data.draft?.layoutJson ?? detail.data.currentVersion?.layoutJson;
    if (!source) {
      setLayout(emptyLayout(detail.data.summary.formDefinitionName));
      setBaseJson("");
      return;
    }
    // Layouts written before sections were editable already carry one section (the form-title section created with the
    // form); they are read unchanged — no migration rewrites a stored or published layout.
    const parsed = tryParseLayout(source);
    if (parsed.ok) {
      setLayout(parsed.layout);
      setBaseJson(serializeLayout(parsed.layout));
    } else {
      setParseError(parsed.error);
    }
  }, [detail.data, layout]);

  useEffect(() => {
    try {
      window.localStorage.setItem(`ef.designer.collapsed.${formDefinitionId}`, JSON.stringify([...collapsed]));
    } catch {
      // Per-viewer convenience only; the designer works without storage.
    }
  }, [collapsed, formDefinitionId]);

  const invalidate = () => Promise.all([queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId] }), queryClient.invalidateQueries({ queryKey: ["forms"] })]);
  const addFieldMutation = useMutation({
    mutationFn: (request: Parameters<typeof api.forms.addField>[1]) => api.forms.addField(formDefinitionId, request).then((r) => r.result),
    onSuccess: async (field) => {
      const target = createAt?.target ?? null;
      setCreateAt(null);
      if (target) {
        const element = newElementFor(field, 1);
        // FD-01: the new field goes to the exact cell it was created from. If that cell was taken meanwhile, it is placed
        // on a new row at the end of the section instead and the designer is told — never on top of another field.
        setLayoutTracked((current) => {
          if (!current) {
            return current;
          }
          const sectionIndex = current.sections.findIndex((section) => section.sectionKey === target.sectionKey);
          if (sectionIndex < 0) {
            return current;
          }
          const placed = placeAtCell(current, sectionIndex, element, target.row, target.column);
          if (placed.ok) {
            return placed.layout;
          }
          setNotice(t("designer.notice.placedOnNewRow", { refusal: refusalMessage(placed.reason) }));
          return placeAtCell(current, sectionIndex, element, appendRow(sectionGrid(current.sections[sectionIndex]!)), 1).layout;
        });
        setSelection({ kind: "element", key: elementKey(element) });
        setView("design");
        announce(t("designer.notice.fieldCreated", { name: field.fieldDisplayName }));
      }
      await invalidate();
    },
  });
  // "Allow multiple entries": the stable group is created on the server (or an unplaced one reused), then placed in the empty section.
  const enableRepeat = useMutation({
    mutationFn: async ({ sectionIndex, existingGroupDefinitionId, parentGroupDefinitionId }: { sectionIndex: number; existingGroupDefinitionId: string | null; parentGroupDefinitionId: string | null }) => {
      if (existingGroupDefinitionId) {
        // An existing group keeps the parent it was created with (C16: nesting is permanent).
        const existing: GroupDefinitionResponse | undefined = (detail.data?.groups ?? []).find((group) => group.groupDefinitionId === existingGroupDefinitionId);
        return { sectionIndex, groupDefinitionId: existingGroupDefinitionId, parentGroupDefinitionId: existing?.parentGroupDefinitionId ?? null };
      }
      const section = layout!.sections[sectionIndex]!;
      // An untitled section's group gets a default display name in the designer's language; its stable key stays "entries".
      const title = section.title?.trim() || t("designer.page.defaultGroupName");
      const existingKeys = new Set((detail.data?.groups ?? []).map((group) => group.groupKey));
      const baseKey = toKey(section.title?.trim() ?? "") || "entries";
      let groupKey = baseKey;
      for (let n = 2; existingKeys.has(groupKey); n += 1) {
        groupKey = `${baseKey}_${n}`.slice(0, 64);
      }
      const group = await api.forms.createGroup(formDefinitionId, { groupKey, groupDisplayName: title.slice(0, 200), ...(parentGroupDefinitionId ? { parentGroupDefinitionId } : {}) }).then((r) => r.result);
      return { sectionIndex, groupDefinitionId: group.groupDefinitionId, parentGroupDefinitionId };
    },
    onSuccess: async ({ sectionIndex, groupDefinitionId, parentGroupDefinitionId }) => {
      setLayoutTracked((current) => (current ? setSectionRepeat(current, sectionIndex, { groupDefinitionId, minOccurrences: 0, maxOccurrences: 10, allowAdd: true, allowRemove: true, allowReorder: true, ...(parentGroupDefinitionId ? { parentGroupDefinitionId } : {}) }) : current));
      announce(t("designer.notice.repeatEnabled"));
      await invalidate();
    },
  });
  // Phase C16 cross-scope move: the server changes the field's group first (refused while it holds values or is published);
  // only then does the canvas move the tile. A refusal leaves the layout and every value unchanged and is shown below the canvas.
  const nestingText = useNestingText();
  const crossScopeMove = useMutation({
    mutationFn: async (request: CrossScopeMoveRequest) => {
      const field = detail.data!.fields.find((candidate) => candidate.fieldDefinitionId === request.fieldDefinitionId)!;
      await api.forms.changeFieldGroup(formDefinitionId, request.fieldDefinitionId, { groupDefinitionId: request.targetGroupDefinitionId, expectedFieldRevision: Number(field.fieldDefinitionRevision) });
      return request;
    },
    onSuccess: async (request) => {
      await invalidate();
      request.commit();
      announce(nestingText("designerNesting.notice.fieldScopeChanged", { name: request.label, section: request.targetSectionTitle }));
    },
  });
  /**
   * Adopts the layout the server stored after a draft save. FD-01 rollback/compatibility safeguard: when the server did not
   * keep explicit column positions it was sent (a server version that predates FD-01 accepts and silently drops them),
   * the designer keeps its own arrangement on screen, leaves it marked unsaved, and reports the save as incomplete instead
   * of presenting the stripped layout as saved. Returns whether the save was adopted as complete.
   */
  const adoptSavedDraft = (sent: FormLayout, savedJson: string): boolean => {
    const parsed = tryParseLayout(savedJson);
    if (!parsed.ok) {
      return false;
    }
    const dropped = droppedPositions(sent, parsed.layout);
    if (dropped.length > 0) {
      setLayout(sent);
      setBaseJson(serializeLayout(parsed.layout));
      setPositionsWarning(dropped.length);
      announce(t("designer.notice.savedWithoutPositions"));
      return false;
    }
    setPositionsWarning(null);
    // Designer-only empty rows are not saved; they stay usable after the save while the arrangement is unchanged.
    setLayout(carryEmptyRows(sent, parsed.layout));
    setBaseJson(serializeLayout(parsed.layout));
    return true;
  };
  const editField = useMutation({
    mutationFn: async ({ fieldId, submission }: { fieldId: string; submission: FieldEditSubmission }) => {
      const field = detail.data!.fields.find((candidate) => candidate.fieldDefinitionId === fieldId)!;
      if (submission.catalogChanged) {
        await api.forms.updateField(formDefinitionId, fieldId, { fieldDisplayName: submission.displayName, fieldDescription: submission.description, expectedFieldRevision: Number(field.fieldDefinitionRevision) });
      }
      const location = layout ? locateField(layout, fieldId) : null;
      if (layout && location && submission.element) {
        const next = updateElement(layout, location.sectionIndex, location.index, () => submission.element!);
        if (serializeLayout(next) !== serializeLayout(layout)) {
          return api.forms.saveDraft(formDefinitionId, { expectedDraftRevision: Number(detail.data?.draft?.draftRevision ?? 0), layoutJson: serializeLayout(next) }).then((r) => ({ draft: r.result, sent: next }));
        }
      }
      return null;
    },
    onSuccess: async (saved) => {
      if (saved) {
        adoptSavedDraft(saved.sent, saved.draft.layoutJson);
      }
      setEditFieldId(null);
      await invalidate();
    },
  });
  const strengthen = useMutation({
    mutationFn: ({ fieldId, request }: { fieldId: string; request: StrengthenFieldProtectionRequest }) => api.forms.strengthenProtection(formDefinitionId, fieldId, request).then((r) => r.result),
    onSuccess: async (_state, { fieldId }) => {
      await invalidate();
      await queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId, "protection", fieldId] });
    },
  });
  const saveDraft = useMutation({
    mutationFn: (current: FormLayout) => api.forms.saveDraft(formDefinitionId, { expectedDraftRevision: Number(detail.data?.draft?.draftRevision ?? 0), layoutJson: serializeLayout(current) }).then((r) => r.result),
    onSuccess: async (draft, sent) => {
      if (adoptSavedDraft(sent, draft.layoutJson)) {
        announce(t("designer.notice.draftSaved", { revision: String(draft.draftRevision) }));
      }
      await invalidate();
    },
  });
  const publish = useMutation({
    mutationFn: () => api.forms.publish(formDefinitionId, { expectedDraftRevision: Number(detail.data?.draft?.draftRevision ?? 0), expectedCurrentVersionNumber: Number(detail.data?.summary.currentVersionNumber ?? 0), changeReason: changeReason.trim() }).then((r) => r.result),
    onSuccess: async () => {
      setPublishOpen(false);
      setChangeReason("");
      setLayout(null);
      setSelection(null);
      await invalidate();
      await queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId, "versions"] });
    },
    // C-188 BF-1: a publish (successful or not) can leave a registration pending; re-read it.
    onSettled: () => queryClient.invalidateQueries({ queryKey: authorityRegistrationKey(formDefinitionId) }),
  });
  // Phase C9 M2 (WP-4): the publish review is read while the dialog is open, for the draft revision it would publish.
  const publishImpact = usePublishImpact(formDefinitionId, Number(detail.data?.draft?.draftRevision ?? 0), publishOpen && detail.data?.draft !== null && detail.data?.draft !== undefined);
  // Publish only on a loaded, current, successful review of exactly this draft revision (the server re-checks on publish).
  const gate = publishGate(publishImpact, Number(detail.data?.draft?.draftRevision ?? 0));
  const restore = useMutation({
    mutationFn: (fromFormVersionId: string) => api.forms.restoreDraft(formDefinitionId, { fromFormVersionId }).then((r) => r.result),
    onSuccess: async () => {
      setLayout(null);
      setSelection(null);
      await invalidate();
    },
  });
  const createRelationship = useMutation({
    mutationFn: () => api.forms.createRelationship(formDefinitionId, { childFormDefinitionId: childFormId!, relationshipDefinitionKey: toKey(relationshipName), relationshipDisplayName: relationshipName.trim(), minimumChildCount: 0, maximumChildCount: Number(maxChildren) }).then((r) => r.result),
    onSuccess: async () => {
      setRelationshipOpen(false);
      setRelationshipName("");
      await invalidate();
    },
  });

  // Unsaved layout changes block accidental SPA navigation (and tab close) until the designer confirms.
  const dirtyRef = useRef(false);
  const blocker = useBlocker({ shouldBlockFn: () => dirtyRef.current, enableBeforeUnload: () => dirtyRef.current, withResolver: true });

  // Ctrl/Cmd+Z and Ctrl/Cmd+Shift+Z / Ctrl+Y on the Design view, outside text inputs (which keep native undo); Escape
  // moves selection to its immediate parent while focus is on the canvas, outside any dialog/menu/listbox (which
  // keep their own Escape-to-close behavior). `shortcuts.current` is refreshed every render (below, once
  // `parentOfSelection` exists) so the listener — created once per `view` — never reads a stale `selection`/`layout`.
  const shortcuts = useRef({ undo, redo, parentOfSelection: (): DesignerSelection => null });
  useEffect(() => {
    if (view !== "design") {
      return;
    }
    const onKey = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement | null;
      if (event.key === "Escape" && !event.ctrlKey && !event.metaKey && target?.closest("[data-designer-canvas]") && !target?.closest('[role="dialog"],[role="menu"],[role="listbox"],[data-radix-popper-content-wrapper]')) {
        const parent = shortcuts.current.parentOfSelection();
        if (parent) {
          event.preventDefault();
          setSelection(parent);
        }
        return;
      }
      if (!(event.ctrlKey || event.metaKey) || target?.closest("input,textarea,select,[contenteditable=true],[role=dialog]")) {
        return;
      }
      const key = event.key.toLowerCase();
      if (key === "z" && !event.shiftKey) {
        event.preventDefault();
        shortcuts.current.undo();
      } else if ((key === "z" && event.shiftKey) || key === "y") {
        event.preventDefault();
        shortcuts.current.redo();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [view]);

  // Phase C3 designer UX refinement: the header + toolbar pin to the top of the page (one scroll surface for the
  // whole designer, not a second one inside it); the nav list and quick inspector stick just below it. The offset is
  // measured, not guessed, so it stays correct however the header wraps (long form names, narrow widths, 400% zoom).
  // A callback ref (not a plain useRef read inside a `[]`-deps effect) because the pinned bar's DOM node does not
  // exist on first mount: the component still returns the loading/error state below until `detail` resolves, so a
  // one-time mount effect would see `pinnedRef.current === null`, skip creating the observer, and never run again —
  // leaving every consumer of `pinnedHeight` (the side nav, the quick inspector) stuck at the initial offset forever.
  const [pinnedNode, setPinnedNode] = useState<HTMLDivElement | null>(null);
  const [pinnedHeight, setPinnedHeight] = useState(0);
  useEffect(() => {
    if (!pinnedNode || typeof ResizeObserver === "undefined") {
      return;
    }
    const observer = new ResizeObserver((entries) => setPinnedHeight(entries[0]?.contentRect.height ?? 0));
    observer.observe(pinnedNode);
    return () => observer.disconnect();
  }, [pinnedNode]);

  if (detail.isPending) {
    return <LoadingBlock label={t("designer.page.loading")} />;
  }
  if (detail.isError) {
    return <ErrorPanel error={detail.error} onRetry={() => void detail.refetch()} />;
  }
  const form = detail.data;
  const canDesign = form.summary.canDesign;
  // G21-F-01: changing the version behaviour also needs the organization owner (the server decides; this only explains the disabled control).
  const canChangeBehavior = canDesign && session.hasCapability("organization.manage");
  const openRename = () => setRenameTarget({ formDefinitionId, formDefinitionName: form.summary.formDefinitionName, formDefinitionRevision: form.summary.formDefinitionRevision, formNameSourceLanguage: form.summary.formNameSourceLanguage });
  // The source name (what Rename edits) is shown with its own language; elsewhere the name follows the §4F chain (FormName).
  const sourceNameAttributes = form.summary.formNameSourceLanguage ? langAttributes(form.summary.formNameSourceLanguage) : { dir: "auto" as const };
  const currentBehavior: VersionBehavior = isVersionBehavior(form.summary.versionBehavior) ? form.summary.versionBehavior : "Latest";
  const behaviorCopy = versionBehaviorCopy(t, currentBehavior);
  const rendererFields: RendererField[] = form.fields.map((field) => ({ fieldDefinitionId: field.fieldDefinitionId, fieldKey: field.fieldKey, fieldDisplayName: field.fieldDisplayName, fieldDataType: field.fieldDataType, optionSelectionMode: field.optionSelectionMode, options: field.options.map((option) => ({ ...option, optionSortOrder: Number(option.optionSortOrder) })), applicationEncrypted: field.fieldProtectionMode === "ApplicationEncrypted", groupDefinitionId: field.groupDefinitionId ?? null }));
  const relationships = form.relationships.map((relationship) => ({ formRelationshipDefinitionId: relationship.formRelationshipDefinitionId, relationshipDisplayName: relationship.relationshipDisplayName, childFormDefinitionName: formNameText(childFormNameSource(relationship)) }));
  const dirty = layout !== null && serializeLayout(layout) !== baseJson;
  dirtyRef.current = dirty;
  const canPublish = form.draft !== null && !dirty;
  const childCandidates = (forms.data ?? []).filter((candidate) => candidate.formDefinitionId !== formDefinitionId && candidate.currentVersionNumber !== null);

  const sectionOfSelection = (): number | null => {
    if (!layout || !selection) {
      return null;
    }
    if (selection.kind === "element") {
      return findElement(layout, selection.key)?.sectionIndex ?? null;
    }
    const index = layout.sections.findIndex((section) => section.sectionKey === selection.sectionKey);
    return index >= 0 ? index : null;
  };
  // Escape moves selection to its immediate parent (a field or empty column to its containing section); a section
  // has no higher parent to move to (Phase C3 usability corrections).
  const parentOfSelection = (): DesignerSelection => {
    if (!layout || !selection || selection.kind === "section") {
      return null;
    }
    const index = sectionOfSelection();
    return index !== null ? { kind: "section", sectionKey: layout.sections[index]!.sectionKey } : null;
  };
  shortcuts.current = { undo, redo, parentOfSelection };
  // Add Section creates a new titled section (what "+ Add Row" used to do; the real "Add Row" below adds a row
  // inside the selected section instead).
  const addSection = () => {
    if (!layout) {
      return;
    }
    if (layout.sections.length >= MAX_SECTIONS) {
      setNotice(t("designer.notice.maxSections", { maximum: MAX_SECTIONS }));
      return;
    }
    const key = newSectionKey(layout);
    setLayoutTracked(insertSection(layout, sectionOfSelection(), key, t("designer.page.newSectionTitle")));
    setView("design");
    setPane("canvas");
    setSelection({ kind: "section", sectionKey: key });
    setRenamingSectionKey(key);
    setNotice(null);
    announce(t("designer.notice.sectionAdded"));
  };
  // Add Row adds exactly one empty row of four independent cells at the end of the selected section (disabled with no
  // section target). Each cell is an exact desktop position; a field placed or dragged into it fills that row (FD-01).
  const addRow = () => {
    if (!layout) {
      return;
    }
    const sectionIndex = sectionOfSelection();
    if (sectionIndex === null) {
      return;
    }
    const section = layout.sections[sectionIndex]!;
    const added = addEmptyRow(layout, sectionIndex);
    setView("design");
    setLayoutTracked(added.layout);
    setSelection({ kind: "slot", sectionKey: section.sectionKey, slotId: `cell-${added.row}-1`, row: added.row, column: 1 });
    setNotice(null);
    announce(t("designer.notice.rowAdded", { row: added.row, section: section.title ?? section.sectionKey }));
  };
  // FD-01 row management: Clear/Delete row or column. An operation that removes fields is confirmed first (and blocked
  // while other fields' rules depend on them); one that removes nothing is applied at once. Both are undoable.
  const requestGridOperation = (operation: GridOperation) => {
    if (!layout) {
      return;
    }
    const plan = planGridOperation(layout, operation);
    if (!plan.ok) {
      setNotice(plan.message);
      announce(plan.message);
      return;
    }
    if (plan.removed.length > 0 || plan.dependencies.length > 0) {
      setGridOperation(plan);
      return;
    }
    applyGridOperation(operation);
  };
  const applyGridOperation = (operation: GridOperation) => {
    if (!layout) {
      return;
    }
    // Re-planned against the current layout, so a confirmation never applies a stale result.
    const plan = planGridOperation(layout, operation);
    setGridOperation(null);
    if (!plan.ok || plan.dependencies.length > 0) {
      const message = plan.ok ? t("designer.notice.dependenciesUnchanged") : plan.message;
      setNotice(message);
      announce(message);
      return;
    }
    setView("design");
    setLayoutTracked(plan.layout);
    setSelection(selectionAfter(plan.layout, operation));
    setNotice(null);
    const label = GRID_OPERATION_LABEL[operation.kind];
    announce(plan.removed.length === 0 ? t("designer.notice.gridApplied", { label, affected: plan.affected }) : t("designer.notice.gridAppliedRemoved", { label, affected: plan.affected, count: plan.removed.length }));
  };
  // Add Column selects the next empty cell after the selection in reading order (the grid always has four columns, so
  // empty cells already exist wherever a row is not full); when every row is full it adds an empty row.
  const addColumn = () => {
    if (!layout) {
      return;
    }
    const target = columnSlotFor(layout, selection);
    if (!target) {
      return;
    }
    const section = layout.sections.find((candidate) => candidate.sectionKey === target.sectionKey)!;
    const cells = sectionGrid(section);
    const from = selection?.kind === "element" ? cells.find((cell) => cell.key === selection.key) : null;
    const afterRow = from ? from.row : selection?.kind === "slot" ? selection.row : 0;
    const afterColumn = from ? from.column + from.span - 1 : selection?.kind === "slot" ? selection.column : 0;
    const next = nextEmptyCell(cells, afterRow, afterColumn);
    setView("design");
    if (next) {
      setSelection({ kind: "slot", sectionKey: section.sectionKey, slotId: `cell-${next.row}-${next.column}`, row: next.row, column: next.column });
      setNotice(t("designer.notice.emptyCellSelected", { section: section.title ?? section.sectionKey, row: next.row, column: next.column }));
      announce(t("designer.notice.emptyCellAnnounce", { row: next.row, column: next.column }));
      return;
    }
    const added = addEmptyRow(layout, layout.sections.indexOf(section));
    setLayoutTracked(added.layout);
    setSelection({ kind: "slot", sectionKey: section.sectionKey, slotId: `cell-${added.row}-1`, row: added.row, column: 1 });
    setNotice(t("designer.notice.rowsFull", { section: section.title ?? section.sectionKey }));
    announce(t("designer.notice.emptyCellAdded"));
  };
  // Place an existing field: selects the first empty cell of the section (adding one empty row when every row is full).
  const placeExisting = () => {
    if (!layout) {
      return;
    }
    const sectionIndex = sectionOfSelection() ?? layout.sections.length - 1;
    const section = layout.sections[sectionIndex]!;
    setView("design");
    const free = emptyCells(sectionGrid(section))[0];
    if (free) {
      setSelection({ kind: "slot", sectionKey: section.sectionKey, slotId: `cell-${free.row}-${free.column}`, row: free.row, column: free.column });
    } else {
      const added = addEmptyRow(layout, sectionIndex);
      setLayoutTracked(added.layout);
      setSelection({ kind: "slot", sectionKey: section.sectionKey, slotId: `cell-${added.row}-1`, row: added.row, column: 1 });
    }
    setPane("properties");
  };
  const toggleCollapse = (sectionKey: string) =>
    setCollapsed((current) => {
      const next = new Set(current);
      if (next.has(sectionKey)) {
        next.delete(sectionKey);
      } else {
        next.add(sectionKey);
      }
      return next;
    });

  const placement = layout ? placedIds(layout) : { fieldIds: new Set<string>(), relationshipIds: new Set<string>() };
  const sectionNameOf = (fieldId: string) => {
    const found = layout ? locateField(layout, fieldId) : null;
    return found ? (layout!.sections[found.sectionIndex]!.title ?? "") : null;
  };

  // Shared by the quick inspector and the Configure Field modal (Phase C3 designer UX refinement) so the two never
  // drift: the modal gets the exact same callbacks, just with layout/onChange later overridden to a local draft.
  const inspectorProps: DesignerInspectorProps | null = layout
    ? {
        layout,
        onChange: setLayoutTracked,
        selection,
        onSelect: (next) => {
          setSelection(next);
          setNotice(null);
        },
        fields: form.fields,
        relationships: form.relationships,
        formDefinitionId,
        canDesign,
        collapsed,
        onToggleCollapse: toggleCollapse,
        onRequestRemoveSection: setRemoveSectionIndex,
        onMoveSection: (sectionIndex, delta) => setLayoutTracked(moveSection(layout, sectionIndex, sectionIndex + delta)),
        onDuplicateSection: (sectionIndex) => {
          const key = newSectionKey(layout);
          setLayoutTracked(duplicateSection(layout, sectionIndex, key));
          setSelection({ kind: "section", sectionKey: key });
        },
        onOpenFieldEditor: (fieldId) => {
          editField.reset();
          setEditFieldId(fieldId);
        },
        onCreateAt: (kind, target) => setCreateAt({ kind, target }),
        onRequestGridOperation: requestGridOperation,
        onOpenRelatedForms: () => setView("relationships"),
        onStrengthen: (fieldId, request) => strengthen.mutate({ fieldId, request }),
        strengthenPending: strengthen.isPending,
        strengthenError: strengthen.error,
        announce,
        // "validation" is the modal's first tab (Phase C3 designer UX refinement removed the General tab; label,
        // type, help text and placeholder live only in the quick inspector).
        onOpenConfig: (key, tab) => setConfigTarget({ key, tab: tab ?? "validation" }),
        groups: form.groups ?? [],
        onEnableRepeat: (sectionIndex, existingGroupDefinitionId, parentGroupDefinitionId) => enableRepeat.mutate({ sectionIndex, existingGroupDefinitionId, parentGroupDefinitionId: parentGroupDefinitionId ?? null }),
        enableRepeatPending: enableRepeat.isPending,
        enableRepeatError: enableRepeat.error,
      }
    : null;

  // "+ Add Row" needs an actual section target (a selected section, a field or a cell within one); unlike "+ Add
  // Column" it does not fall back to the last section when nothing is selected.
  const sectionTargetIndex = sectionOfSelection();

  const toolbar = (
    <div role="group" aria-label={t("designer.toolbar.label")} className="flex flex-wrap items-center gap-2 rounded-panel border border-line bg-surface p-2">
      {canDesign ? (
        <>
          <DropdownMenu.Root>
            <DropdownMenu.Trigger asChild>
              <Button variant="secondary" icon={ActionIcons.add}>
                {t("designer.toolbar.addField")} <Caret />
              </Button>
            </DropdownMenu.Trigger>
            <DropdownMenu.Portal>
              <DropdownMenu.Content align="start" sideOffset={6} className={`${menuContentClass} min-w-56`}>
                {[
                  { key: "new", label: t("designer.toolbar.newField"), run: () => setCreateAt({ kind: "field", target: layout ? columnSlotFor(layout, selection) : null }) },
                  { key: "documents", label: t("designer.toolbar.newDocuments"), run: () => setCreateAt({ kind: "documents", target: layout ? columnSlotFor(layout, selection) : null }) },
                  { key: "existing", label: t("designer.toolbar.placeExisting"), run: placeExisting },
                ].map((item) => (
                  <DropdownMenu.Item key={item.key} onSelect={item.run} className={menuItemClass}>
                    {item.label}
                  </DropdownMenu.Item>
                ))}
              </DropdownMenu.Content>
            </DropdownMenu.Portal>
          </DropdownMenu.Root>
          <Button variant="secondary" icon={ActionIcons.add} onClick={addSection} disabled={!layout}>
            {t("designer.toolbar.addSection")}
          </Button>
          <Button variant="secondary" icon={ActionIcons.add} onClick={addRow} disabled={!layout || sectionTargetIndex === null} title={!layout || sectionTargetIndex !== null ? undefined : t("designer.toolbar.addRowHint")}>
            {t("designer.toolbar.addRow")}
          </Button>
          <Button variant="secondary" icon={ActionIcons.add} onClick={addColumn} disabled={!layout || !columnSlotFor(layout, selection)}>
            {t("designer.toolbar.addColumn")}
          </Button>
          <span aria-hidden="true" className="mx-1 hidden h-6 w-px bg-line sm:inline-block" />
          <Button variant="ghost" disabled={undoStack.current.length === 0} onClick={undo} aria-label={t("designer.toolbar.undoAria")} title={t("designer.toolbar.undoTitle")}>
            <UndoIcon /> {t("designer.toolbar.undo")}
          </Button>
          <Button variant="ghost" disabled={redoStack.current.length === 0} onClick={redo} aria-label={t("designer.toolbar.redoAria")} title={t("designer.toolbar.redoTitle")}>
            <UndoIcon flip /> {t("designer.toolbar.redo")}
          </Button>
        </>
      ) : null}
      <div className="ml-auto flex flex-wrap items-center gap-2">
        <Button variant="secondary" aria-pressed={view === "preview"} onClick={() => setView(view === "preview" ? "design" : "preview")}>
          <EyeIcon /> {t("designer.toolbar.preview")}
        </Button>
        {canDesign ? (
          <>
            <Button busy={saveDraft.isPending} disabled={!layout || !dirty} onClick={() => layout && saveDraft.mutate(layout)}>
              <SaveIcon /> {t("designer.toolbar.saveDraft")}
            </Button>
            <Button variant="secondary" disabled={!canPublish} onClick={() => setPublishOpen(true)} title={dirty ? t("designer.toolbar.saveBeforePublish") : undefined}>
              {t("designer.toolbar.publish")}
            </Button>
          </>
        ) : null}
      </div>
    </div>
  );

  const designView = layout ? (
    <div className="flex flex-col gap-3">
      <div role="group" aria-label={t("designer.views.panesLabel")} className="flex gap-2 lg:hidden">
        {(["canvas", "properties"] as const).map((option) => (
          <Button key={option} variant={pane === option ? "primary" : "secondary"} aria-pressed={pane === option} onClick={() => setPane(option)} className="flex-1">
            {option === "canvas" ? t("designer.views.paneCanvas") : t("designer.views.paneProperties")}
          </Button>
        ))}
      </div>
      {/* lg:items-start: without it, CSS Grid's default align-items:stretch makes the inspector column match the
          canvas's full (often very tall) height, and a position:sticky element stretched to span its entire
          scrollable range does not stick in Chromium — it just tracks normal flow. SideNavTabs' own grid already has
          this; this was the one grid missing it, which is why the inspector (and nothing else) failed to stay pinned
          on a tall canvas. */}
      <div className="grid min-w-0 grid-cols-1 gap-4 lg:items-start lg:grid-cols-[minmax(0,1fr)_20rem] xl:grid-cols-[minmax(0,1fr)_22rem]">
        <div className={`min-w-0 ${pane === "canvas" ? "" : "hidden lg:block"}`} aria-label={t("designer.views.canvasLabel")} role="region" data-designer-canvas="">
          <DesignerCanvas
            layout={layout}
            onChange={setLayoutTracked}
            fields={rendererFields}
            relationships={relationships}
            readOnly={!canDesign}
            selection={selection}
            onSelect={(next) => {
              setSelection(next);
              setNotice(null);
            }}
            onRefused={setNotice}
            onRequestGridOperation={canDesign ? requestGridOperation : undefined}
            collapsed={collapsed}
            onToggleCollapse={toggleCollapse}
            renamingSectionKey={renamingSectionKey}
            onRenamingSectionChange={setRenamingSectionKey}
            onRequestRemoveSection={setRemoveSectionIndex}
            onOpenConfig={(key) => {
              setSelection({ kind: "element", key });
              setConfigTarget({ key, tab: "validation" });
            }}
            announce={announce}
            onCrossScopeMove={canDesign ? (request) => crossScopeMove.mutate(request) : undefined}
          />
          {crossScopeMove.error ? (
            <div className="mt-3" data-cross-scope-refusal>
              <ErrorPanel error={crossScopeMove.error} />
            </div>
          ) : null}
        </div>
        {/* Sticky, not scroll-capped: the quick panel is short by design (Phase C3 designer UX refinement), so it never
            needs a scrollbar of its own — it just stays in view, offset below the pinned header, while the canvas scrolls. */}
        <div className={`min-w-0 lg:sticky ${pane === "properties" ? "" : "hidden lg:block"}`} style={{ top: pinnedHeight + 16 }}>
          <DesignerInspector {...inspectorProps!} />
        </div>
      </div>
    </div>
  ) : (
    <LoadingBlock />
  );

  const fieldsView = (
    <Card
      title={t("designer.fields.catalogTitle")}
      actions={
        canDesign ? (
          <>
            <Button size="sm" variant="secondary" onClick={() => setOptionListsOpen(true)}>
              {t("designer.fields.optionLists")}
            </Button>
            <Button size="sm" variant="secondary" onClick={() => setConceptsOpen(true)}>
              {conceptText("designer.fieldConcepts.open")}
            </Button>
            <Button size="sm" variant="secondary" onClick={() => setCreateAt({ kind: "documents", target: null })}>
              {t("designer.addField.titleDocuments")}
            </Button>
            <Button size="sm" onClick={() => setCreateAt({ kind: "field", target: null })}>
              {t("designer.addField.titleField")}
            </Button>
          </>
        ) : null
      }
    >
      <p className="text-sm text-muted">{t("designer.fields.intro")}</p>
      <DataTable
        caption={t("designer.fields.caption")}
        rowKey={(row) => row.fieldDefinitionId}
        rows={form.fields}
        emptyMessage={t("designer.fields.empty")}
        columns={[
          { key: "name", header: t("designer.fields.colField"), isRowHeader: true, render: (row) => row.fieldDisplayName },
          { key: "key", header: t("designer.fields.colKey"), render: (row) => <code>{row.fieldKey}</code> },
          { key: "type", header: t("designer.fields.colType"), render: (row) => fieldTypeLabel(t, row.fieldDataType, row.optionSelectionMode) },
          { key: "placement", header: t("designer.fields.colSection"), render: (row) => sectionNameOf(row.fieldDefinitionId) ?? <span className="text-muted">{t("designer.fields.notPlaced")}</span> },
          {
            key: "protection",
            header: t("designer.fields.colProtection"),
            render: (row) => {
              const classification = codeLabel(t, CLASSIFICATION_KEY, row.fieldClassification);
              return row.fieldProtectionMode === "ApplicationEncrypted" ? <Badge tone="success">{t("designer.fields.encrypted", { classification })}</Badge> : <Badge tone="warning">{t("designer.fields.plaintext", { classification })}</Badge>;
            },
          },
          { key: "options", header: t("designer.fields.colOptions"), render: (row) => (row.options.length === 0 ? "" : row.options.map((option) => (option.isActive ? option.optionDisplayText : t("designer.fields.inactiveOption", { option: option.optionDisplayText }))).join(", ")) },
          { key: "status", header: t("designer.fields.colStatus"), render: (row) => <Badge tone={fieldLifecycleTone(row.lifecycleStatus)}>{fieldLifecycleLabel(t, row.lifecycleStatus)}</Badge> },
          {
            key: "actions",
            header: t("designer.fields.colActions"),
            isActions: true,
            render: (row) => (
              <RowActions
                overflowLabel={t("designer.fields.moreActions", { name: row.fieldDisplayName })}
                primary={
                  <Button size="sm" variant="secondary" aria-label={canDesign ? t("designer.fields.editAria", { name: row.fieldDisplayName }) : t("designer.fields.viewAria", { name: row.fieldDisplayName })} onClick={() => { editField.reset(); setEditFieldId(row.fieldDefinitionId); }}>
                    {canDesign ? t("designer.fields.edit") : t("designer.fields.view")}
                  </Button>
                }
                overflow={fieldOverflow(row)}
              />
            ),
          },
        ]}
      />
    </Card>
  );

  function fieldOverflow(row: FieldDefinitionResponse) {
    if (!layout) {
      return [];
    }
    const placed = placement.fieldIds.has(row.fieldDefinitionId);
    const key = elementKey(newElementFor(row, 1));
    const items: Array<{ key: string; label: string; run: () => void }> = placed
      ? [{ key: "show", label: t("designer.fields.showOnCanvas"), run: () => { setSelection({ kind: "element", key }); setView("design"); } }]
      : canDesign
        ? [{ key: "place", label: t("designer.fields.placeOnCanvas"), run: placeExisting }]
        : [];
    if (placed && canDesign) {
      items.push({
        key: "unplace",
        label: t("designer.fields.removeFromLayout"),
        run: () => {
          const found = findElement(layout, key);
          if (found) {
            // FD-01: every other field keeps its position (the section is pinned first).
            setLayoutTracked(removeFromGrid(layout, key));
            announce(t("designer.notice.fieldUnplaced", { name: row.fieldDisplayName }));
          }
        },
      });
    }
    return items.map((item) => ({ key: item.key, content: <button type="button" onClick={item.run}>{item.label}</button> }));
  }

  const views: Array<{ value: View; label: ReactNode; icon: ReactNode; content: ReactNode }> = [
    { value: "design", label: t("designer.views.design"), icon: <NavIcon d="M4 20h4L18.5 9.5a2.8 2.8 0 0 0-4-4L4 16v4zM13.5 6.5l4 4" />, content: designView },
    { value: "fields", label: <>{t("designer.views.fields")} <Count n={form.fields.length} /></>, icon: <NavIcon d="M3 5h18v14H3zM3 10h18M3 15h18M9 5v14" />, content: fieldsView },
    { value: "rules", label: t("designer.views.rules"), icon: <NavIcon d="M6 3v12M18 9a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM6 21a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM18 9a9 9 0 0 1-9 9" />, content: layout ? <RulesView layout={layout} fields={form.fields} onEdit={(key) => { setSelection({ kind: "element", key }); setPane("properties"); setView("design"); setConfigTarget({ key, tab: "rules" }); }} /> : <LoadingBlock /> },
    {
      value: "preview",
      label: t("designer.views.preview"),
      icon: <NavIcon d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z" />,
      content: layout ? <PreviewView layout={layout} fields={rendererFields} /> : <LoadingBlock />,
    },
    {
      value: "versions",
      label: t("designer.views.versions"),
      icon: <NavIcon d="M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5M12 7v5l3 3" />,
      content: (
        <Card title={t("designer.versions.title")}>
          <p className="text-sm text-muted">{t("designer.versions.intro")}</p>
          {versions.isPending ? <LoadingBlock label={t("designer.versions.loading")} /> : null}
          {versions.isError ? <ErrorPanel error={versions.error} onRetry={() => void versions.refetch()} /> : null}
          {versions.data ? (
            <DataTable
              caption={t("designer.versions.caption")}
              rowKey={(row) => row.formVersionId}
              rows={versions.data}
              emptyMessage={t("designer.versions.empty")}
              columns={[
                { key: "v", header: t("designer.versions.colVersion"), isRowHeader: true, render: (row) => t("designer.versions.number", { version: String(row.versionNumber) }) },
                { key: "reason", header: t("designer.versions.colReason"), render: (row) => row.changeReason },
                { key: "published", header: t("designer.versions.colPublished"), render: (row) => getActiveFormatter().instant(row.publishedOn) },
                { key: "restored", header: t("designer.versions.colRestored"), render: (row) => (row.restoredFromFormVersionId ? restoredFromLabel(t, versions.data ?? [], row.restoredFromFormVersionId) : "") },
                {
                  key: "actions",
                  header: t("designer.fields.colActions"),
                  isActions: true,
                  render: (row) => <RowActions overflowLabel={t("designer.versions.moreActions", { version: String(row.versionNumber) })} primary={canDesign ? <Button size="sm" variant="secondary" busy={restore.isPending} onClick={() => restore.mutate(row.formVersionId)}>{t("designer.versions.restore")}</Button> : null} />,
                },
              ]}
            />
          ) : null}
          {versions.data ? <VersionComparePanel formDefinitionId={formDefinitionId} versions={versions.data} draftRevision={form.draft ? Number(form.draft.draftRevision) : null} /> : null}
        </Card>
      ),
    },
    {
      value: "settings",
      label: t("designer.views.settings"),
      icon: <NavIcon d="M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM19.4 15l1.6 1-2 3.5-1.8-.7a7 7 0 0 1-2.2 1.3L14.7 22h-4l-.3-1.9a7 7 0 0 1-2.2-1.3l-1.8.7-2-3.5 1.6-1a7 7 0 0 1 0-2.6L4.4 11l2-3.5 1.8.7a7 7 0 0 1 2.2-1.3L10.7 3h4l.3 1.9a7 7 0 0 1 2.2 1.3l1.8-.7 2 3.5-1.6 1a7 7 0 0 1 0 2.6z" />,
      content: (
        <Card title={t("designer.settings.title")}>
          <dl className="grid grid-cols-1 gap-x-6 gap-y-2 text-sm sm:grid-cols-[12rem_1fr]">
            <dt className="font-medium">{t("designer.settings.formName")}</dt>
            <dd className="flex flex-wrap items-center gap-2">
              {/* The source name (the text Rename edits), bidi-isolated in its own language. */}
              <bdi className="break-words" {...sourceNameAttributes}>
                {form.summary.formDefinitionName}
              </bdi>
              {canDesign ? (
                <Button size="sm" variant="secondary" icon={ActionIcons.edit} onClick={openRename}>
                  {t("designer.settings.editName")}
                </Button>
              ) : null}
            </dd>
            <dt className="font-medium">{t("designer.settings.recordLayout")}</dt>
            <dd className="flex flex-wrap items-center gap-2">
              <span>{behaviorCopy.label}</span>
              {canDesign ? (
                <Button
                  size="sm"
                  variant="secondary"
                  icon={ActionIcons.edit}
                  aria-label={t("designer.behavior.submit")}
                  disabled={!canChangeBehavior}
                  aria-describedby={canChangeBehavior ? undefined : "designer-behavior-owner-hint"}
                  onClick={() => setBehaviorTarget({ formDefinitionId, formDefinitionName: form.summary.formDefinitionName, formDefinitionRevision: form.summary.formDefinitionRevision, versionBehavior: currentBehavior })}
                >
                  {t("designer.settings.change")}
                </Button>
              ) : null}
              <span className="basis-full text-muted">{behaviorCopy.summary}</span>
              {canDesign && !canChangeBehavior ? (
                <span id="designer-behavior-owner-hint" className="basis-full text-muted">
                  {t("designer.settings.recordLayoutOwnerOnly")}
                </span>
              ) : null}
            </dd>
            <dt className="font-medium">{t("designer.settings.description")}</dt>
            <dd>
              {form.summary.formDefinitionDescription ? (
                <bdi {...sourceNameAttributes}>{form.summary.formDefinitionDescription}</bdi>
              ) : (
                <span className="text-muted">{t("designer.settings.none")}</span>
              )}
            </dd>
            <dt className="font-medium">{t("designer.settings.currentVersion")}</dt>
            <dd>{form.summary.currentVersionNumber === null ? t("designer.page.notPublished") : t("designer.versions.number", { version: String(form.summary.currentVersionNumber) })}</dd>
            <dt className="font-medium">{t("designer.settings.draft")}</dt>
            <dd>{form.draft ? t("designer.settings.revision", { revision: String(form.draft.draftRevision) }) : t("designer.page.noDraft")}</dd>
            <dt className="font-medium">{t("designer.settings.identity")}</dt>
            <dd>
              <code className="break-all">{formDefinitionId}</code>
            </dd>
          </dl>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="secondary" onClick={() => setView("access")}>
              {t("designer.views.access")}
            </Button>
            <Button size="sm" variant="secondary" onClick={() => setView("relationships")}>
              {t("designer.views.relationships")}
            </Button>
          </div>
        </Card>
      ),
    },
    { value: "access", label: t("designer.views.access"), icon: <NavIcon d="M5 11h14v10H5zM8 11V7a4 4 0 0 1 8 0v4" />, content: <div className="flex flex-col gap-4"><FormAccessPanel formDefinitionId={formDefinitionId} canManage={canDesign} /><FormRecordSecurityPolicyCard formDefinitionId={formDefinitionId} /></div> },
    {
      value: "relationships",
      label: <>{t("designer.views.relationships")} <Count n={form.relationships.length} /></>,
      icon: <NavIcon d="M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7" />,
      content: (
        <Card title={t("designer.relationships.title")} actions={canDesign ? <Button size="sm" onClick={() => setRelationshipOpen(true)}>{t("designer.relationships.add")}</Button> : null}>
          <p className="text-sm text-muted">{t("designer.relationships.intro")}</p>
          <DataTable
            caption={t("designer.relationships.caption")}
            rowKey={(row) => row.formRelationshipDefinitionId}
            rows={form.relationships}
            emptyMessage={t("designer.relationships.empty")}
            columns={[
              { key: "name", header: t("designer.relationships.colList"), isRowHeader: true, render: (row) => row.relationshipDisplayName },
              { key: "child", header: t("designer.relationships.colChild"), render: (row) => <FormName form={childFormNameSource(row)} /> },
              { key: "bounds", header: t("designer.relationships.colBounds"), render: (row) => t("designer.relationships.bounds", { minimum: String(row.minimumChildCount), maximum: String(row.maximumChildCount) }) },
              { key: "placement", header: t("designer.relationships.colPlaced"), render: (row) => (placement.relationshipIds.has(row.formRelationshipDefinitionId) ? t("designer.relationships.onCanvas") : <span className="text-muted">{t("designer.relationships.notPlaced")}</span>) },
              { key: "status", header: t("designer.fields.colStatus"), render: (row) => <Badge tone="neutral">{codeLabel(t, RELATIONSHIP_LIFECYCLE_KEY, row.lifecycleStatus)}</Badge> },
              {
                key: "actions",
                header: t("designer.fields.colActions"),
                isActions: true,
                render: (row) => {
                  const key = `rel:${row.formRelationshipDefinitionId}`;
                  const placed = placement.relationshipIds.has(row.formRelationshipDefinitionId);
                  return (
                    <RowActions
                      overflowLabel={t("designer.fields.moreActions", { name: row.relationshipDisplayName })}
                      primary={
                        placed ? (
                          <Button size="sm" variant="secondary" aria-label={t("designer.relationships.showAria", { name: row.relationshipDisplayName })} onClick={() => { setSelection({ kind: "element", key }); setView("design"); }}>
                            {t("designer.fields.view")}
                          </Button>
                        ) : canDesign ? (
                          <Button size="sm" variant="secondary" aria-label={t("designer.relationships.placeAria", { name: row.relationshipDisplayName })} onClick={placeExisting}>
                            {t("designer.relationships.place")}
                          </Button>
                        ) : null
                      }
                    />
                  );
                },
              },
            ]}
          />
        </Card>
      ),
    },
  ];

  const header = (
    <div className="flex flex-col gap-2">
      <Link to="/app/forms" className="inline-flex min-h-9 items-center gap-1 self-start rounded-control text-sm font-medium text-muted underline-offset-4 hover:text-body hover:underline">
        <span aria-hidden="true">←</span> {t("designer.page.allForms")}
      </Link>
      <p className="text-xl font-bold leading-tight">{t("designer.page.title")}</p>
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
        <h1 className="break-words text-base font-semibold leading-snug">
          <FormName form={form.summary} />
        </h1>
        {canDesign ? (
          <Button size="sm" variant="ghost" icon={ActionIcons.edit} aria-label={t("designer.page.editNameAria", { name: formNameText(form.summary) })} onClick={openRename}>
            {t("designer.settings.editName")}
          </Button>
        ) : null}
        {canDesign ? (
          // Phase C14 (R-PG036-5): PG-036 form translations, under the same design authority as the designer.
          <Link to="/app/forms/$formDefinitionId/translations" params={{ formDefinitionId }} className="inline-flex min-h-9 items-center rounded-control px-2 text-sm font-medium underline underline-offset-4" data-designer-translations-link>
            {t("designer.page.translations")}
          </Link>
        ) : null}
      </div>
      <div className="flex flex-wrap gap-1.5">
        <Badge tone={form.draft ? "success" : "neutral"}>{form.draft ? t("designer.page.draftRevision", { revision: String(form.draft.draftRevision) }) : t("designer.page.noDraft")}</Badge>
        <Badge tone={form.summary.currentVersionNumber === null ? "neutral" : "info"}>{form.summary.currentVersionNumber === null ? t("designer.page.notPublished") : t("designer.page.publishedVersion", { version: String(form.summary.currentVersionNumber) })}</Badge>
        {!canDesign ? <Badge tone="danger">{t("designer.page.readOnly")}</Badge> : null}
      </div>
      <div role="status" aria-live="polite" className="min-h-0">
        {dirty ? (
          <span className="inline-flex items-center gap-1.5 text-sm font-medium text-body">
            <span aria-hidden="true" className="h-2.5 w-2.5 rounded-full bg-[#b45309]" />
            {t("designer.page.unsaved")}
          </span>
        ) : null}
      </div>
    </div>
  );

  return (
    // Form Designer usability corrections: label, control, then help text in every field here (and in the dialogs
    // it opens — Configure Field, Add/Edit Field, Option lists, Publish, Remove section — since Radix dialogs portal
    // their DOM elsewhere but stay inside this React tree). The record-entry form keeps its own tested order
    // (FieldLayoutProvider's default) unaffected.
    <FieldLayoutProvider helpAfterControl>
      <div className="sr-only" role="status" aria-live="polite">
        {announcement}
      </div>
      {parseError ? (
        <StatusMessage tone="danger" title={t("designer.page.parseErrorTitle")}>
          {/* Technical parser detail (English, no code), shown as is. */}
          <span lang="en">{parseError}</span>
        </StatusMessage>
      ) : null}
      {behaviorNotice !== null ? (
        <StatusMessage
          tone="success"
          title={t("designer.page.behaviorChangedTitle")}
          actions={
            <Button size="sm" variant="ghost" onClick={() => setBehaviorNotice(null)}>
              {t("designer.page.dismiss")}
            </Button>
          }
        >
          {t("designer.page.behaviorChanged", { summary: versionBehaviorCopy(t, behaviorNotice).summary })}
        </StatusMessage>
      ) : null}
      {renamedNotice !== null ? (
        <StatusMessage
          tone="success"
          title={t("designer.page.renamedTitle")}
          actions={
            <Button size="sm" variant="ghost" onClick={() => setRenamedNotice(null)}>
              {t("designer.page.dismiss")}
            </Button>
          }
        >
          {t("designer.page.renamedBody", { name: renamedNotice })}
        </StatusMessage>
      ) : null}
      <AuthorityRegistrationNotice formDefinitionId={formDefinitionId} />
      {/* Phase C3 designer UX refinement: the form name, draft status and primary actions stay reachable while the
          canvas (or any tab's content) scrolls, without a second independently-scrolling box. Height is measured
          (pinnedRef) so the nav list and quick inspector below can offset by exactly this much. */}
      {/* max-h/overflow-y-auto is a safety net, not the normal case: at ordinary widths and zoom this content fits and
          never scrolls. Only when the header and toolbar together would be taller than most of a very short viewport
          (e.g. 400% zoom) does this bar get its own short scroll, so Save draft/Publish stay reachable instead of
          being permanently covered — never content "inaccessible" the way an un-clamped sticky block would leave it. */}
      <div ref={setPinnedNode} className="sticky top-0 z-20 -mx-4 flex max-h-[70vh] flex-col gap-2 overflow-y-auto bg-page px-4 pb-2 pt-2 sm:-mx-0 sm:px-0 sm:pt-0">
        {header}
        {toolbar}
      </div>
      <SideNavTabs
        label={t("designer.views.navLabel")}
        value={view}
        onValueChange={(next) => setView(next as View)}
        stickyTop={pinnedHeight + 16}
        items={views.map((item) => ({
          value: item.value,
          label: item.label,
          icon: item.icon,
          content: (
            <div className="flex min-w-0 flex-col gap-3 pt-3">
              {notice && item.value === "design" ? (
                <StatusMessage tone="info" title={t("designer.page.layoutGridTitle")}>
                  {notice}
                </StatusMessage>
              ) : null}
              {positionsWarning !== null ? (
                <StatusMessage tone="warning" title={t("designer.page.positionsTitle")}>
                  {t("designer.notice.positionsDropped", { count: positionsWarning })}
                </StatusMessage>
              ) : null}
              {saveDraft.isError ? <ErrorPanel error={saveDraft.error} /> : null}
              {restore.isError ? <ErrorPanel error={restore.error} /> : null}
              {item.content}
            </div>
          ),
        }))}
      />
      <RenameFormDialog target={renameTarget} onClose={() => setRenameTarget(null)} onRenamed={setRenamedNotice} />
      <VersionBehaviorDialog target={behaviorTarget} onClose={() => setBehaviorTarget(null)} onChanged={setBehaviorNotice} />
      {configTarget && inspectorProps ? <FieldConfigModal {...inspectorProps} open configKey={configTarget.key} initialTab={configTarget.tab} onClose={() => setConfigTarget(null)} /> : null}

      {removeSectionIndex !== null && layout ? (
        <RemoveSectionDialog
          layout={layout}
          sectionIndex={removeSectionIndex}
          onClose={() => setRemoveSectionIndex(null)}
          onConfirm={(next, message) => {
            setLayoutTracked(next);
            setRemoveSectionIndex(null);
            setSelection(null);
            announce(message);
          }}
        />
      ) : null}
      {gridOperation && layout ? (
        <GridOperationDialog
          plan={gridOperation}
          sectionTitle={layout.sections.find((candidate) => candidate.sectionKey === gridOperation.operation.sectionKey)?.title?.trim() || gridOperation.operation.sectionKey}
          fieldName={(fieldDefinitionId) => form.fields.find((candidate) => candidate.fieldDefinitionId === fieldDefinitionId)?.fieldDisplayName ?? t("designer.page.unknownField")}
          onConfirm={() => applyGridOperation(gridOperation.operation)}
          onClose={() => setGridOperation(null)}
        />
      ) : null}
      {editFieldId !== null && form.fields.some((candidate) => candidate.fieldDefinitionId === editFieldId) ? (
        <EditFieldDialog
          field={form.fields.find((candidate) => candidate.fieldDefinitionId === editFieldId)!}
          location={layout ? locateField(layout, editFieldId) : null}
          canEdit={canDesign}
          pending={editField.isPending}
          error={editField.error}
          onSave={(submission) => editField.mutate({ fieldId: editFieldId, submission })}
          onClose={() => setEditFieldId(null)}
          formDefinitionId={formDefinitionId}
          onStrengthen={(request) => strengthen.mutate({ fieldId: editFieldId, request })}
          strengthenPending={strengthen.isPending}
          strengthenError={strengthen.error}
        />
      ) : null}
      {optionListsOpen ? <OptionListsDialog open onOpenChange={setOptionListsOpen} canDesign={canDesign} /> : null}
      {conceptsOpen ? <FieldConceptsDialog open onOpenChange={setConceptsOpen} /> : null}
      {createAt ? (
        <AddFieldDialog
          kind={createAt.kind}
          group={(() => {
            const section = createAt.target && layout ? layout.sections.find((candidate) => candidate.sectionKey === createAt.target!.sectionKey) : undefined;
            return section?.repeat ? { groupDefinitionId: section.repeat.groupDefinitionId, sectionTitle: section.title ?? section.sectionKey } : undefined;
          })()}
          open
          onOpenChange={(open) => (open ? undefined : setCreateAt(null))}
          pending={addFieldMutation.isPending}
          error={addFieldMutation.error}
          onSubmit={(request) => addFieldMutation.mutate(request)}
        />
      ) : null}

      <Dialog
        open={publishOpen}
        onOpenChange={setPublishOpen}
        title={t("designer.versions.publishTitle")}
        description={t("designer.versions.publishDescription", { revision: String(form.draft?.draftRevision ?? 0), version: String(Number(form.summary.currentVersionNumber ?? 0) + 1) })}
        size="large"
        locked={publish.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setPublishOpen(false)} disabled={publish.isPending}>
              {t("designer.page.cancel")}
            </Button>
            <Button busy={publish.isPending} disabled={changeReason.trim().length < 3 || !gate.allowed} onClick={() => (gate.allowed ? publish.mutate() : undefined)}>
              {t("designer.versions.publishConfirm")}
            </Button>
          </>
        }
      >
        <PublishReview impact={publishImpact} onRetry={() => void publishImpact.refetch()} />
        <TextInput label={t("designer.versions.colReason")} value={changeReason} required maxLength={500} onChange={(event) => setChangeReason(event.target.value)} />
        <PublishGateNote gate={gate} />
        {publish.isError ? <ErrorPanel error={publish.error} /> : null}
      </Dialog>

      <Dialog
        open={relationshipOpen}
        onOpenChange={setRelationshipOpen}
        title={t("designer.relationships.dialogTitle")}
        description={t("designer.relationships.dialogDescription")}
        locked={createRelationship.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setRelationshipOpen(false)} disabled={createRelationship.isPending}>
              {t("designer.page.cancel")}
            </Button>
            <Button busy={createRelationship.isPending} disabled={!childFormId || relationshipName.trim().length === 0} onClick={() => createRelationship.mutate()}>
              {t("designer.relationships.add")}
            </Button>
          </>
        }
      >
        <Select
          label={t("designer.relationships.colChild")}
          value={childFormId}
          required
          options={childCandidates.map((candidate) => ({ value: candidate.formDefinitionId, label: t("designer.relationships.childOption", { name: formNameText(candidate), version: String(candidate.currentVersionNumber) }) }))}
          placeholder={childCandidates.length === 0 ? t("designer.relationships.publishOtherFirst") : t("designer.relationships.chooseChild")}
          onValueChange={setChildFormId}
        />
        <TextInput label={t("designer.relationships.listName")} value={relationshipName} required maxLength={200} helpText={t("designer.relationships.keyHelp", { key: toKey(relationshipName) || t("designer.relationships.keyDerived") })} onChange={(event) => setRelationshipName(event.target.value)} />
        <TextInput label={t("designer.relationships.maxItems")} value={maxChildren} inputMode="numeric" onChange={(event) => setMaxChildren(event.target.value)} />
        {createRelationship.isError ? <ErrorPanel error={createRelationship.error} /> : null}
      </Dialog>

      <Dialog
        open={blocker.status === "blocked"}
        onOpenChange={(open) => (open ? undefined : blocker.reset?.())}
        title={t("designer.page.discardTitle")}
        description={t("designer.page.discardDescription")}
        footer={
          <>
            <Button variant="secondary" onClick={() => blocker.reset?.()}>
              {t("designer.page.stay")}
            </Button>
            <Button variant="danger" onClick={() => blocker.proceed?.()}>
              {t("designer.page.leave")}
            </Button>
          </>
        }
      >
        <p className="text-sm text-muted">{t("designer.page.saveFirst")}</p>
      </Dialog>
    </FieldLayoutProvider>
  );
}

function readCollapsed(formDefinitionId: string): Set<string> {
  try {
    const stored = window.localStorage.getItem(`ef.designer.collapsed.${formDefinitionId}`);
    const parsed: unknown = stored ? JSON.parse(stored) : [];
    return new Set(Array.isArray(parsed) ? parsed.filter((value): value is string => typeof value === "string") : []);
  } catch {
    return new Set();
  }
}

function PreviewView({ layout, fields }: { layout: FormLayout; fields: RendererField[] }) {
  const t = useText();
  const [breakpoint, setBreakpoint] = useState<Breakpoint>("desktop");
  // A new record starts with each dropdown's default selection; everything else is synthetic input.
  const [values, setValues] = useState<Record<string, string>>(() => initialValues(layout, fields));
  const width = breakpoint === "phone" ? "max-w-[320px]" : breakpoint === "tablet" ? "max-w-[768px]" : "max-w-full";
  return (
    <Card
      title={t("designer.views.preview")}
      actions={
        <div role="group" aria-label={t("designer.views.previewWidth")} className="flex flex-wrap gap-1">
          {(["phone", "tablet", "desktop"] as const).map((option) => (
            <Button key={option} size="sm" variant={breakpoint === option ? "primary" : "secondary"} aria-pressed={breakpoint === option} onClick={() => setBreakpoint(option)}>
              {option === "phone" ? t("designer.views.previewPhone") : option === "tablet" ? t("designer.views.previewTablet") : t("designer.views.previewDesktop")}
            </Button>
          ))}
        </div>
      }
    >
      <p className="text-sm text-muted">{t("designer.views.previewIntro")}</p>
      <div className={`w-full ${width} rounded-control border border-dashed border-input bg-page p-3`}>
        <FormRenderer
          layout={layout}
          fields={fields}
          values={values}
          breakpoint={breakpoint}
          onChange={(key, value) => setValues((current) => ({ ...current, [key]: value }))}
          renderRelatedList={(element) => <PreviewSlot label={element.label || t("designer.views.previewRelated")} detail={t("designer.views.previewRelatedDetail")} />}
          renderDocumentCollection={(element) => <PreviewSlot label={element.label || t("designer.views.previewDocuments")} detail={t("designer.views.previewMaxFiles", { count: element.upload?.maxFiles ?? 20 })} />}
        />
      </div>
    </Card>
  );
}

function PreviewSlot({ label, detail }: { label: string; detail: string }) {
  return (
    <div className="rounded-control border border-dashed border-input bg-surface p-3">
      <p className="font-medium">{label}</p>
      <p className="text-sm text-muted">{detail}</p>
    </div>
  );
}

function RulesView({ layout, fields, onEdit }: { layout: FormLayout; fields: readonly FieldDefinitionResponse[]; onEdit: (elementKey: string) => void }) {
  const t = useText();
  const sources = new Map(fields.map((field) => [field.fieldDefinitionId, { fieldDefinitionId: field.fieldDefinitionId, fieldKey: field.fieldKey, fieldDataType: field.fieldDataType, optionSelectionMode: field.optionSelectionMode, fieldDisplayName: field.fieldDisplayName }]));
  const optionLabel = (fieldId: string, key: string) => fields.find((field) => field.fieldDefinitionId === fieldId)?.options.find((option) => option.optionKey === key)?.optionDisplayText ?? key;
  // Catalog field names and option texts are designer texts in the form's source language (R-PG036-7).
  const contentLanguage = sourceLanguageOf(layout);
  const rows = layout.sections
    .flatMap((section) => section.elements.map((element) => ({ section, element })))
    .filter((entry): entry is { section: FormLayout["sections"][number]; element: FieldElement } => entry.element.kind === "field" && (entry.element.visibleWhen !== undefined || entry.element.requiredWhen !== undefined || entry.element.readOnly === true || entry.element.showInForm === false || entry.element.optionFilter !== undefined));
  const cycle = findRuleCycle(layout);
  const filterCycle = findOptionFilterCycle(layout);
  return (
    <Card title={t("designer.views.rulesTitle")}>
      <p className="text-sm text-muted">{t("designer.views.rulesIntro")}</p>
      {cycle ? (
        <StatusMessage tone="danger" title={t("designer.views.ruleCycleTitle")}>
          {t("designer.views.ruleCycleBody", { path: cycle.map((id) => fields.find((field) => field.fieldDefinitionId === id)?.fieldDisplayName ?? id).join(" → ") })}
        </StatusMessage>
      ) : null}
      {filterCycle ? (
        <StatusMessage tone="danger" title={t("designer.views.filterCycleTitle")}>
          {t("designer.views.filterCycleBody", { path: filterCycle.map((id) => fields.find((field) => field.fieldDefinitionId === id)?.fieldDisplayName ?? id).join(" → ") })}
        </StatusMessage>
      ) : null}
      <DataTable
        caption={t("designer.views.rulesCaption")}
        rowKey={(row) => row.element.fieldDefinitionId}
        rows={rows}
        emptyMessage={t("designer.views.rulesEmpty")}
        columns={[
          { key: "field", header: t("designer.fields.colField"), isRowHeader: true, render: (row) => row.element.label || (fields.find((field) => field.fieldDefinitionId === row.element.fieldDefinitionId)?.fieldDisplayName ?? t("designer.page.unknownField")) },
          { key: "visible", header: t("designer.views.colShownWhen"), render: (row) => (row.element.visibleWhen ? <ConditionSummary condition={row.element.visibleWhen} fieldsById={sources} optionLabel={optionLabel} contentLanguage={contentLanguage} /> : <span className="text-muted">{t("designer.views.always")}</span>) },
          { key: "required", header: t("designer.views.colRequired"), render: (row) => (row.element.required ? t("designer.views.always") : row.element.requiredWhen ? <RequiredWhen message={t("designer.views.requiredWhen", { condition: FORM_NAME_SLOT })} summary={<ConditionSummary condition={row.element.requiredWhen} fieldsById={sources} optionLabel={optionLabel} contentLanguage={contentLanguage} />} /> : <span className="text-muted">{t("designer.views.no")}</span>) },
          {
            key: "flags",
            header: t("designer.views.colBehavior"),
            render: (row) =>
              [
                row.element.readOnly ? t("designer.page.readOnly") : null,
                row.element.showInForm === false ? t("designer.views.flagNotInForm") : null,
                row.element.clearWhenHidden ? t("designer.views.flagClearsWhenHidden") : null,
                row.element.optionFilter ? t("designer.views.flagChoicesDependOn", { name: fields.find((field) => field.fieldDefinitionId === row.element.optionFilter!.parentFieldDefinitionId)?.fieldDisplayName ?? t("designer.views.flagAnotherDropdown") }) : null,
                row.section.repeat ? t("designer.views.flagPerEntry") : null,
              ]
                .filter(Boolean)
                .join(", ") || <span className="text-muted">{t("designer.views.standard")}</span>,
          },
          { key: "actions", header: t("designer.fields.colActions"), isActions: true, render: (row) => <Button size="sm" variant="secondary" aria-label={t("designer.views.editRulesAria", { name: row.element.label || t("designer.views.fieldFallback") })} onClick={() => onEdit(elementKey(row.element))}>{t("designer.views.editRules")}</Button> },
        ]}
      />
    </Card>
  );
}

function Count({ n }: { n: number }) {
  return <span className="ml-1 rounded-full bg-page px-1.5 text-xs font-medium text-muted">{n}</span>;
}

const iconProps = { width: 18, height: 18, viewBox: "0 0 24 24", fill: "none", stroke: "currentColor", strokeWidth: 2, strokeLinecap: "round", strokeLinejoin: "round", "aria-hidden": true } as const;

function NavIcon({ d }: { d: string }) {
  return (
    <svg {...iconProps}>
      <path d={d} />
    </svg>
  );
}

function Caret() {
  return (
    <svg {...iconProps} width={14} height={14}>
      <path d="M6 9l6 6 6-6" />
    </svg>
  );
}

function UndoIcon({ flip = false }: { flip?: boolean }) {
  return (
    <svg {...iconProps} width={16} height={16} className={flip ? "-scale-x-100" : undefined}>
      <path d="M9 14L4 9l5-5M4 9h11a5 5 0 0 1 0 10h-3" />
    </svg>
  );
}

function EyeIcon() {
  return (
    <svg {...iconProps} width={16} height={16}>
      <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z" />
      <circle cx="12" cy="12" r="3" />
    </svg>
  );
}

function SaveIcon() {
  return (
    <svg {...iconProps} width={16} height={16}>
      <path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2zM17 21v-8H7v8M7 3v5h8" />
    </svg>
  );
}

/** Phase C9 M2: "Restored from" names the source version when it is known. */
function restoredFromLabel(t: DesignerPageText, versions: ReadonlyArray<{ formVersionId: string; versionNumber: number | string }>, formVersionId: string): string {
  const source = versions.find((version) => version.formVersionId === formVersionId);
  return source ? t("designer.versions.number", { version: String(source.versionNumber) }) : t("designer.versions.earlier");
}

/** "When {condition}" with the condition summary element (its own language marks) in place of the slot. */
function RequiredWhen({ message, summary }: { message: string; summary: ReactNode }) {
  const [before = "", ...rest] = message.split(FORM_NAME_SLOT);
  return (
    <>
      {before}
      {rest.length > 0 ? summary : null}
      {rest.join("")}
    </>
  );
}
