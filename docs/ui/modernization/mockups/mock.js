/* Interactivity for the proposal mockups (review only; not application code).
   - Buttons with aria-expanded toggle the next .menu or [data-panel] sibling.
   - Tabs switch aria-selected (content stays; this is a mockup).
   - Pager Previous/Next update the "a–b of n" text.
   - Segmented controls (.seg) switch aria-pressed; toggles (.toggle) and checkboxes (.chk) flip.
   - Clicking outside closes open menus. Esc closes menus and side panels marked data-closable. */
(function () {
  const closeMenus = () => document.querySelectorAll(".menu[data-open]").forEach((m) => { m.removeAttribute("data-open"); m.style.display = "none"; const b = m._trigger; if (b) b.setAttribute("aria-expanded", "false"); });
  document.addEventListener("click", (e) => {
    const t = e.target.closest("button, [role=tab], .toggle, .chk, .row-sel");
    if (!t) { if (!e.target.closest(".menu")) closeMenus(); return; }
    if (t.matches("[role=tab]")) {
      t.closest("[role=tablist]").querySelectorAll("[role=tab]").forEach((x) => x.setAttribute("aria-selected", x === t ? "true" : "false"));
      return;
    }
    if (t.closest(".seg") && t.tagName === "BUTTON") {
      t.closest(".seg").querySelectorAll("button").forEach((x) => x.setAttribute("aria-pressed", x === t ? "true" : "false"));
      return;
    }
    if (t.classList.contains("toggle")) { t.classList.toggle("on"); return; }
    if (t.classList.contains("chk")) { t.classList.toggle("on"); t.innerHTML = t.classList.contains("on") ? '<svg class="i s"><use href="#check"/></svg>' : ""; return; }
    if (t.hasAttribute("aria-expanded")) {
      const panel = t.closest(".menu-demo")?.querySelector(".menu") || t.parentElement.querySelector(".menu") || document.querySelector(t.getAttribute("aria-controls") ? "#" + t.getAttribute("aria-controls") : null);
      const open = t.getAttribute("aria-expanded") === "true";
      if (panel && panel.classList.contains("menu")) {
        closeMenus();
        if (!open) { panel.style.display = "block"; panel.setAttribute("data-open", "1"); panel._trigger = t; t.setAttribute("aria-expanded", "true"); }
        e.stopPropagation();
        return;
      }
      if (panel) { panel.hidden = open; t.setAttribute("aria-expanded", open ? "false" : "true"); const c = t.querySelector("svg"); if (c) c.style.transform = open ? "" : "rotate(180deg)"; return; }
      t.setAttribute("aria-expanded", open ? "false" : "true");
      return;
    }
    const pager = t.closest(".pager");
    if (pager && /^(Next|Previous|Suivant|Précédent)$/.test(t.textContent.trim())) {
      const label = pager.querySelector(".help");
      const m = label && label.textContent.match(/(\d+)[–-](\d+) of (\d+)/);
      if (m) {
        let a = +m[1], b = +m[2], n = +m[3], size = b - a + 1;
        if (t.textContent.trim() === "Next" && b < n) { a += size; b = Math.min(b + size, n); } else if (t.textContent.trim() === "Previous" && a > 1) { a -= size; b = a + size - 1; }
        label.textContent = `${a}–${b} of ${n}`;
        pager.querySelectorAll("button").forEach((x) => { if (x.textContent.trim() === "Previous") x.toggleAttribute("aria-disabled", a === 1); if (x.textContent.trim() === "Next") x.toggleAttribute("aria-disabled", b >= n); });
      }
      return;
    }
    if (t.closest(".sidepanel") && t.getAttribute("aria-label") === "Close panel") { t.closest(".sidepanel").style.display = "none"; return; }
  });
  document.addEventListener("keydown", (e) => { if (e.key === "Escape") closeMenus(); });
  // Activity rows: clicking the chevron shows/hides the details block.
  document.querySelectorAll(".ev").forEach((row) => {
    const btn = row.querySelector("button[aria-label^='Show details'], button[aria-label^='Hide details']");
    if (!btn) return;
    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      let det = row.querySelector(".det");
      if (!det) { det = document.createElement("div"); det.className = "det"; det.innerHTML = '<p class="help">Details for this activity: actor, outcome, correlation identifier and the evidence link appear here. Values of Confidential or Restricted fields are never shown.</p>'; row.appendChild(det); det.hidden = true; }
      det.hidden = !det.hidden;
      btn.setAttribute("aria-expanded", det.hidden ? "false" : "true");
      btn.setAttribute("aria-label", det.hidden ? "Show details" : "Hide details");
      btn.querySelector("svg").style.transform = det.hidden ? "" : "rotate(180deg)";
    });
  });
})();
