import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";

type StudioRuntime = Pick<ElsaStudioModuleApi["runtime"], "hostId" | "identity">;

// Which Studio host this is and who is signed in, captured at registration as the dialog service is (dialogs.ts).
let runtime: StudioRuntime | undefined;

export function setStudioRuntime(value: StudioRuntime) {
  runtime = value;
}

export function getStudioRuntime(): StudioRuntime | undefined {
  return runtime;
}
