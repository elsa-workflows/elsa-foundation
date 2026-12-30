import { StudioHttpError } from "@elsa-workflows/studio-sdk";
import { getNotifications } from "../shared/notifications";

/** The server deleted, but could not unpublish: for this page that is a deletion, with a warning that has to outlive the dialog or row. */
export async function warnWhenStillPublished(name: string, deletion: Promise<void>) {
  try { await deletion; }
  catch (error) {
    const stillPublished = error instanceof StudioHttpError && (error.payload as { errorCode?: string } | null)?.errorCode === "deleted-still-published";
    if (!stillPublished) throw error;
    getNotifications().notify({ level: "warning", title: `Deleted ${name}, but unpublishing failed`, message: error.message });
  }
}
