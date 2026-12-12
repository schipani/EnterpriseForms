import { ActionIcons, Button, IconButton, OverflowMenu, TextInput } from "@enterpriseforms/ui";
import { useText } from "../i18n";
import { DOCUMENT_FILTERS, DOCUMENT_SORTS, type DocumentFilter, type DocumentSort } from "../model/documentList";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const ArrowDownUp = ActionIcons.sort;
const ListFilter = ActionIcons.filter;

/**
 * Search, filter and sort of the Documents section: a search field with the Filter and Sort menus in its actions slot (one row, the shared
 * field layout). The menus are choice menus: the current choice is checked and announced.
 */
export function DocumentsToolbar({ search, onSearch, filter, onFilter, sort, onSort }: { search: string; onSearch: (value: string) => void; filter: DocumentFilter; onFilter: (value: DocumentFilter) => void; sort: DocumentSort; onSort: (value: DocumentSort) => void }) {
  const t = useText();
  const sortName = t(`documents.sort.${sort}`);
  return (
    <TextInput
      label={<span className="sr-only">{t("documents.toolbar.search")}</span>}
      type="search"
      placeholder={t("documents.toolbar.search")}
      value={search}
      onChange={(event) => onSearch(event.target.value)}
      actions={
        <>
          <OverflowMenu
            label={t("documents.toolbar.filterLabel")}
            items={DOCUMENT_FILTERS.map((value) => ({ key: value, checked: filter === value, onSelect: () => onFilter(value), content: t(`documents.filter.${value}`) }))}
            trigger={
              <Button variant="secondary" icon={ListFilter}>
                {filter === "all" ? t("documents.toolbar.filter") : t("documents.toolbar.filterCurrent", { filter: t(`documents.filter.${filter}`) })}
              </Button>
            }
          />
          <OverflowMenu
            label={t("documents.toolbar.sortLabel")}
            items={DOCUMENT_SORTS.map((value) => ({ key: value, checked: sort === value, onSelect: () => onSort(value), content: t(`documents.sort.${value}`) }))}
            trigger={
              <IconButton label={t("documents.toolbar.sortCurrent", { sort: sortName })} className="border border-secondary-border bg-secondary">
                <ArrowDownUp aria-hidden="true" focusable="false" strokeWidth={1.75} className="h-5 w-5" />
              </IconButton>
            }
          />
        </>
      }
    />
  );
}
