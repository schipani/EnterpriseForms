import { RequestCoordinator } from "@enterpriseforms/work-queue";
import { expect, it, vi } from "vitest";
import { createApiClient } from "./index";

it("sends the head revision as If-Match and a fresh Idempotency-Key for each logical settings save", async () => {
  const transport = vi.fn<(input: string, init: RequestInit) => Promise<Response>>(async () => new Response("{}", { status: 200, headers: { "Content-Type": "application/json" } }));
  const coordinator = new RequestCoordinator({ fetchImpl: transport });
  coordinator.setSecurityContext({ organizationId: "org", csrfToken: "csrf", authorizationEpoch: "1" });
  const api = createApiClient(coordinator);
  const request = { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca" };

  await api.regional.updateSettings(request, 21);
  await api.regional.updateSettings(request, 21);

  const headers = transport.mock.calls.map((call) => call[1].headers as Record<string, string>);
  expect(transport.mock.calls[0]![0]).toBe("/api/v1/organization/settings");
  expect(headers[0]!["If-Match"]).toContain("21");
  expect(headers[0]!["Idempotency-Key"]).toEqual(expect.any(String));
  expect(headers[1]!["Idempotency-Key"]).not.toBe(headers[0]!["Idempotency-Key"]);
});
