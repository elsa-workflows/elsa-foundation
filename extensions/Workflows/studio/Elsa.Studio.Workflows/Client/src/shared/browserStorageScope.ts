/** The backend and principal that a record in the browser's storage belongs to, so that another user never reads it. */
export interface BrowserStorageScope {
  backend: string;
  subject: string;
  tenantId: string;
}
