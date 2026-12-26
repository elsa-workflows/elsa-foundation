import {notifyStudioNavigationGuardReleased, createAuthenticatedHttpClient, createEndpointContext, createHttpClient, createSignalRAccessTokenFactory, getBackendCapabilities, invalidateBackendCapabilities, resolveBackendPath, StudioHttpError, type AuthProviderManager, type AuthSession, type StudioApiCapabilityDocument, type StudioBackendProfile, type StudioEndpointContext, type StudioHttpClient, type StudioRequestInit} from "./index";
import type {StudioManagedBackendSession} from "./moduleHost";

export function studioConnectionNonce() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)),byte=>byte.toString(16).padStart(2,"0")).join("");
}

export class StudioBackendConnection implements StudioManagedBackendSession {
  readonly key: string;
  readonly context: StudioEndpointContext;
  private readonly abort = new AbortController();
  private writes = 0;
  private ended = false;
  private capabilityRefresh = 0;
  capabilities: StudioApiCapabilityDocument | null = null;
  discoveryError?: string;

  constructor(readonly profile: StudioBackendProfile, readonly manager: AuthProviderManager | null, readonly identity: AuthSession) {
    profile = this.profile = Object.freeze({...profile});
    identity = this.identity = Object.freeze({...identity,roles:[...identity.roles],permissions:[...identity.permissions]});
    this.key = JSON.stringify([profile.id,profile.baseUrl,identity.subject ?? "anonymous",identity.tenantId ?? "default",studioConnectionNonce()]);
    const boundAuth = manager ? {
      getAccessToken:async () => {this.assertActive();const token = await manager.getAccessToken();this.assertActive();return token;},
      refresh:async () => {this.assertActive();const session = await manager.refresh();this.assertActive();return session;}
    } : null;
    const raw = manager ? createEndpointContext(profile.baseUrl) : {
      ...createEndpointContext(profile.baseUrl),
      http:createHttpClient(profile.baseUrl,{fetch:(input,init) => fetch(input,{...init,credentials:"omit"})})
    };
    if (manager) raw.http = createAuthenticatedHttpClient(profile.baseUrl,boundAuth!,{requireAuthorization:true});
    const run = async <T>(url: string, init: StudioRequestInit | undefined, write: boolean, action: (url:string,init:StudioRequestInit) => Promise<T>, hostAction=false): Promise<T> => {
      this.assertActive();
      if (write) this.writes++;
      try {
        const signal = init?.signal ? AbortSignal.any([this.abort.signal,init.signal]) : this.abort.signal;
        let path:string;
        if (hostAction && /^https?:/i.test(url)) {
          // Prepared workflow HTTP stimuli intentionally target host routes outside the API shell.
          const target = new URL(url);
          if (target.origin !== new URL(profile.baseUrl).origin || target.username || target.password) throw new Error("HTTP actions must stay on the selected backend host.");
          path = target.href;
        } else path = resolveBackendPath(profile.baseUrl,url);
        const result = await action(path,{...init,signal,...(write ? {retryOnUnauthorized:false} : {})});
        this.assertActive();
        return result;
      } catch (error) {
        // When the session ended, that explains the failure better than the answer to this request.
        this.assertActive();
        throw error;
      } finally { if (write && --this.writes === 0) notifyStudioNavigationGuardReleased(); }
    };
    const mutates = (init?: StudioRequestInit) => !["GET","HEAD","OPTIONS"].includes((init?.method ?? "GET").toUpperCase());
    const http: StudioHttpClient = {
      requestJson: (url,init) => run(url,init,mutates(init),(path,options) => raw.http.requestJson(path,options)),
      getJson: (url,init) => run(url,init,false,(path,options) => raw.http.getJson(path,options)),
      postJson: (url,body,init) => run(url,init,true,(path,options) => raw.http.postJson(path,body,options)),
      putJson: (url,body,init) => run(url,init,true,(path,options) => raw.http.putJson(path,body,options)),
      deleteJson: (url,init) => run(url,init,true,(path,options) => raw.http.deleteJson(path,options)),
      postForm: (url,body,init) => run(url,init,true,(path,options) => raw.http.postForm(path,body,options)),
      ...(raw.http.getJsonWithHeaders ? {getJsonWithHeaders:<T,>(url:string,init?:StudioRequestInit) => run(url,init,false,(path,options) => raw.http.getJsonWithHeaders!<T>(path,options))} : {}),
      ...(raw.http.requestResponse ? {requestResponse:(url:string,init?:StudioRequestInit) => run(url,init,mutates(init),(path,options) => raw.http.requestResponse!(path,options),true)} : {})
    };
    this.context = {...raw,http,accessTokenFactory:boundAuth ? createSignalRAccessTokenFactory(boundAuth) : undefined};
  }
  get pendingWrites() { return this.writes; }
  private identityMatches() {
    const current = this.manager?.getSession();
    return !current || current.status === this.identity.status && current.subject === this.identity.subject && current.tenantId === this.identity.tenantId;
  }
  get disposed() { return this.ended || !this.identityMatches(); }
  private assertActive() {
    if (!this.disposed) return;
    if (!this.ended) this.retire();
    throw new DOMException(this.endedReason(),"AbortError");
  }
  /** Screens show this as the reason why a request failed. */
  private endedReason() {
    if (this.identityMatches()) return "The previous backend connection has ended.";
    if (this.manager?.getSession().status === "anonymous") return "Your session has ended. Sign in again to continue.";
    return "The backend identity has changed. Reconnect before continuing.";
  }
  async refreshCapabilities() {
    this.assertActive();
    const generation = ++this.capabilityRefresh;
    invalidateBackendCapabilities(this.context);
    try {
      const capabilities = await getBackendCapabilities(this.context);
      this.assertActive();
      if (generation === this.capabilityRefresh) {this.capabilities = capabilities;this.discoveryError = undefined;}
      return capabilities;
    } catch (error) {if (!this.ended && generation === this.capabilityRefresh) {this.capabilities = null;this.discoveryError = studioConnectionError(error);}throw error; }
  }
  dispose() {
    if (this.writes) throw new Error("Wait for backend changes to finish before switching.");
    this.retire();
  }
  retire() {
    this.ended = true;
    this.abort.abort();
    invalidateBackendCapabilities(this.context);
  }
}

/** Why a backend could not be reached, in words for the user. Never repeats what the server sent, which can be anything. */
export function studioConnectionError(error: unknown): string {
  if (error instanceof StudioHttpError) {
    if (error.status === 401) return "Sign in to use this backend.";
    if (error.status === 403) return "You don't have permission to use this backend.";
    if (error.status >= 500) return "The server answered with an error. Try again later, or look in its log.";
    // A web server without Elsa answers 404, or 200 with a page of its own.
    return "There is no Elsa server at this address.";
  }
  // What fetch throws without an answer; its own text differs per browser.
  if (error instanceof TypeError) return "The server did not answer. Check that it is running and that you are connected.";
  return error instanceof Error ? error.message : "The backend could not be reached.";
}
