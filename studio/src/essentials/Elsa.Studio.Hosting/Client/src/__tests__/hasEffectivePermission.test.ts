import { expect, it } from "vitest";
import { hasEffectivePermission } from "../auth/hasEffectivePermission";
import { anonymousAuthSession, type AuthSession } from "../auth/types";
import { sessionMay } from "../auth/useMay";

it("mirrors the server permission wildcard, subtree, normalization, and manage-to-read rules", () => {
  const allowsRead = (grant: string) => hasEffectivePermission([grant], "workflows/design:read");
  expect(allowsRead("*")).toBe(true);
  expect(allowsRead("*:read")).toBe(true);
  expect(allowsRead("workflows/*:manage")).toBe(true);
  expect(allowsRead("WORKFLOWS/DESIGN:MANAGE")).toBe(true);
  expect(allowsRead("workflows/design:*")).toBe(true);
  expect(allowsRead("workflows/design:read")).toBe(true);
  expect(allowsRead("workflows/design:manage:create")).toBe(false);
  expect(allowsRead(" workflows/design:read")).toBe(false);
  expect(allowsRead("workflows//design:read")).toBe(false);
  expect(allowsRead("workflows/design/*/read:manage")).toBe(false);
  expect(allowsRead("workflows/design:re*ad")).toBe(false);
});

it("holds only a signed-in user to their permissions, because a server without sign-in tells none", () => {
  expect(sessionMay(undefined, "orders:manage")).toBe(true);
  expect(sessionMay(anonymousAuthSession, "orders:manage")).toBe(true);
  const signedIn = (permissions: string[]) => ({ ...anonymousAuthSession, status: "authenticated", permissions }) as AuthSession;
  expect(sessionMay(signedIn(["*:read"]), "orders:manage")).toBe(false);
  expect(sessionMay(signedIn(["orders:*"]), "orders:manage")).toBe(true);
});
