import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;

let available = ["Secured", "Protected"];
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ organization: { documentSecurityPolicy: async () => ({ result: { availableDocumentSecurityLevels: available } }) } }),
}));
const { DocumentSecuritySection, normalizeDocumentSecurity } = await import("./DocumentSecuritySection");

describe("normalizeDocumentSecurity", () => {
  it("drops levels below the minimum and repairs the default", () => {
    expect(normalizeDocumentSecurity({ permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Protected", defaultDocumentSecurityLevel: "Secured" })).toEqual({ permittedDocumentSecurityLevels: ["Protected"], minimumDocumentSecurityLevel: "Protected", defaultDocumentSecurityLevel: "Protected" });
  });
  it("never leaves no permitted level", () => {
    expect(normalizeDocumentSecurity({ permittedDocumentSecurityLevels: [], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" }).permittedDocumentSecurityLevels).toEqual(["Secured"]);
  });
});

describe("DocumentSecuritySection", () => {
  const renderIt = (onChange = vi.fn(), settings = undefined as never) => ({ onChange, ...render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><DocumentSecuritySection settings={settings} canDesign onChange={onChange} /></QueryClientProvider>) });

  it("edits the permitted levels as a consistent setting", async () => {
    const { onChange } = renderIt();
    await userEvent.click(await screen.findByRole("checkbox", { name: /Protected/ }));
    expect(onChange).toHaveBeenCalledWith({ permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" });
  });

  it("does not offer Protected when the organization does not", async () => {
    available = ["Secured"];
    renderIt();
    expect(await screen.findByText(/Not available: the organization does not offer Protected documents/)).toBeInTheDocument();
    available = ["Secured", "Protected"];
  });
});
