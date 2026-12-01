import { render } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { CyclePath } from "./RulesTab";

/** C14 phase 4: a rule-cycle path marks each field name with the form's source language; unknown names stay interface text. */
describe("CyclePath", () => {
  it("marks known field names with the source language and keeps the order with arrows", () => {
    const names: Record<string, string> = { a: "الاسم", b: "الحالة" };
    const { container } = render(<CyclePath ids={["a", "b", "x", "a"]} name={(id) => names[id] ?? "unknown field"} known={(id) => id in names} language="ar" />);
    expect(container.textContent).toBe("الاسم → الحالة → unknown field → الاسم");
    const marked = [...container.querySelectorAll("[lang]")];
    expect(marked.map((element) => [element.textContent, element.getAttribute("lang"), element.getAttribute("dir")])).toEqual([
      ["الاسم", "ar", "rtl"],
      ["الحالة", "ar", "rtl"],
      ["الاسم", "ar", "rtl"],
    ]);
  });
});
