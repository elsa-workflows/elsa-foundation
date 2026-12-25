import {
  anonymousAuthSession, createBackendAuthProviderManager, reviewStudioNavigation, StudioHttpError,
  studioBackendCapabilitiesChangedEvent, StudioBackendConnection as PreparedBackend,
  studioConnectionError as connectionError,
  type AuthProviderManager, type AuthSession, type StudioDialogApi, type StudioBackendProfile, type StudioEndpointContext
} from "@elsa-workflows/studio-sdk";
export { StudioBackendConnection as PreparedBackend, studioConnectionError as connectionError } from "@elsa-workflows/studio-sdk";
import type { BackendRuntimeConfig } from "./runtime";


const profileLimit = 32;
const profileBytes = 32 * 1024;
const selectionKey = "elsa.studio.backend.selection.v1";
const pendingKey = "elsa.studio.backend.sign-in.v1";

function readSessionValue(key: string): string | null {
  try { return sessionStorage.getItem(key); }
  catch { return null; }
}

/** Opaque cryptographic generation IDs also work on HTTP development hosts. */
export function backendConnectionNonce() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)),byte=>byte.toString(16).padStart(2,"0")).join("");
}

export function canonicalBackendUrl(value: string, origin = window.location.origin) {
  const url = new URL(value || origin, origin);
  if (!/^https?:$/.test(url.protocol) || url.username || url.password || url.search || url.hash || value.includes("\\") || value.length > 2048)
    throw new Error("Enter an address that starts with http:// or https://, without a user name, a password, ? or #.");
  url.pathname = `${url.pathname.replace(/\/+$/, "")}/`;
  return url.toString();
}

export function validatePersonalProfiles(value: unknown): StudioBackendProfile[] {
  if (!Array.isArray(value) || value.length > profileLimit) throw new Error(`You can keep at most ${profileLimit} backends of your own.`);
  if (new TextEncoder().encode(JSON.stringify(value)).length > profileBytes) throw new Error("Your backends take up too much space. Use shorter names or addresses, or delete one.");
  const ids = new Set<string>();
  return value.map((entry: unknown) => {
    if (!entry || typeof entry !== "object") throw new Error("Invalid backend profile.");
    const item = entry as Record<string, unknown>;
    if (Object.keys(item).some(key => !["id","name","baseUrl","environment","authenticationProfile"].includes(key))
      || typeof item.id !== "string" || !/^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$/.test(item.id) || item.id === "default" || ids.has(item.id)
      || typeof item.name !== "string" || !item.name.trim() || item.name.length > 80
      || typeof item.baseUrl !== "string" || !/^https?:\/\//.test(item.baseUrl)
      || !["Development","Test","Production"].includes(item.environment as string)
      || (item.authenticationProfile !== undefined && (typeof item.authenticationProfile !== "string" || item.authenticationProfile.length > 64)))
      throw new Error("Invalid backend profile metadata.");
    ids.add(item.id);
    return { id:item.id, name:item.name.trim(), baseUrl:canonicalBackendUrl(item.baseUrl), environment:item.environment as StudioBackendProfile["environment"],
      ...(item.authenticationProfile ? {authenticationProfile:item.authenticationProfile as string} : {}), source:"personal" };
  });
}

function metadata(profile: StudioBackendProfile) {
  const {id,name,baseUrl,environment,authenticationProfile} = profile;
  return {id,name,baseUrl,environment,...(authenticationProfile ? {authenticationProfile} : {})};
}

/** Why the user's own backends could not be read or changed. Studio's own server keeps them, not the backend. */
function profileStoreError(error: unknown): string {
  if (error instanceof StudioHttpError) {
    if (error.status === 401) return "Sign in to Studio again.";
    if (error.status === 403) return "You don't have permission to keep your own backends.";
    if (error.status === 409) return "Your backends changed somewhere else at the same moment. Try again.";
    return "The Studio server answered with an error. Try again.";
  }
  if (error instanceof TypeError) return "The Studio server did not answer. Check your connection and try again.";
  return error instanceof Error ? error.message : "Try again.";
}

export interface BackendConnectionsSnapshot {
  profiles: StudioBackendProfile[];
  active: PreparedBackend | null;
  loading: boolean;
  busy: boolean;
  error: string | null;
  profileError: string | null;
  signInProfile: string | null;
}

/** One controller per Studio host identity and browser document. Selected backend state never owns it. */
export class BackendConnections {
  private snapshot: BackendConnectionsSnapshot;
  private readonly listeners = new Set<() => void>();
  private readonly configured: StudioBackendProfile[];
  private personal: StudioBackendProfile[] = [];
  private revision?: string;
  private operation = 0;
  private ended = false;
  private readonly abort = new AbortController();
  private initializing?: Promise<void>;
  private signInCandidate: {profile:StudioBackendProfile;manager:AuthProviderManager} | null = null;
  private readonly localKey: string;
  readonly defaultId: string;
  readonly allowPersonal: boolean;
  /** False for a user who can use their own backends, but not add or change any. */
  readonly canChangePersonal: boolean;

  constructor(readonly config: BackendRuntimeConfig, readonly hostContext: StudioEndpointContext, readonly hostManager: AuthProviderManager | null,
    readonly hostIdentity: AuthSession, readonly dialogs: Pick<StudioDialogApi, "confirm">,
    private readonly commitNavigation: (url:string) => void = url => window.location.assign(url)) {
    const declared = config.backends?.profiles ?? [];
    this.configured = declared.length ? declared.map(item => ({...item,baseUrl:canonicalBackendUrl(item.baseUrl),source:"configuration" as const})) : [
      {id:"default",name:"Default backend",baseUrl:canonicalBackendUrl(config.backendBaseUrl ?? ""),environment:"Development",source:"configuration"}
    ];
    this.defaultId = config.backends?.defaultId ?? this.configured[0].id;
    // The Studio host asks for these exact permissions and, unlike a backend, doesn't accept a wildcard.
    const may = (permission: string) => hostIdentity.status !== "authenticated" || hostIdentity.permissions.includes(permission);
    this.allowPersonal = config.backends?.allowPersonalProfiles !== false && may("studio/preferences:read");
    this.canChangePersonal = this.allowPersonal && may("studio/preferences:write");
    this.localKey = `elsa.studio.backend-profiles.v1:${JSON.stringify([window.location.origin,config.hostId ?? "default",hostIdentity.subject ?? "anonymous",hostIdentity.tenantId ?? "default"])}`;
    this.snapshot = {profiles:this.configured,active:null,loading:true,busy:false,error:null,profileError:null,signInProfile:null};
  }
  dispose() {this.ended=true;this.abort.abort();this.operation++;this.signInCandidate=null;this.snapshot.active?.retire();this.listeners.clear();}
  get authenticationProfiles() { return Object.keys(this.config.backends?.authenticationProfiles ?? {}); }
  getSnapshot = () => this.snapshot;
  subscribe = (listener:() => void) => { this.listeners.add(listener); return () => { this.listeners.delete(listener); }; };
  private assertActive() {if(this.ended)throw new DOMException("The backend management lifetime has ended.","AbortError");}
  private update(value: Partial<BackendConnectionsSnapshot>) { if(this.ended)return; this.snapshot = {...this.snapshot,...value}; for (const listener of this.listeners) listener(); }
  private async loadPersonal() {
    if (!this.allowPersonal) return;
    if (this.hostIdentity.status !== "authenticated") {
      const stored = localStorage.getItem(this.localKey);
      const value = stored ? JSON.parse(stored) as {revision?:string;profiles:unknown} : {profiles:[]};
      this.personal = validatePersonalProfiles(value.profiles);
      this.revision = value.revision;
    } else {
      try {
        const document = await this.hostContext.http.getJson<{revision:string;value:{profiles:unknown}}>(this.config.profileApiPath,{signal:this.abort.signal});
        this.personal = validatePersonalProfiles(document.value.profiles);
        this.revision = document.revision;
      } catch (error) {
        if (!(error instanceof StudioHttpError && error.status === 404)) throw error;
        this.personal = [];
        this.revision = undefined;
      }
    }
    const configured = new Set(this.configured.map(item => item.id));
    this.personal = this.personal.filter(item => !configured.has(item.id));
  }
  /** Reads the personal profiles again, for example after they changed in another browser tab. */
  async reloadProfiles() {
    let profileError:string|null = null;
    try { await this.loadPersonal(); }
    catch (error) { profileError = profileStoreError(error); }
    this.update({profiles:[...this.configured,...this.personal],profileError});
  }
  initialize() { return this.initializing ??= this.initializeCore(); }
  private async initializeCore() {
    await this.reloadProfiles();
    if(this.ended)return;
    const query = new URLSearchParams(window.location.search);
    // A resource URL without a backend reference means the configured default, never another tab's last choice.
    const id = query.get("backend") ?? (window.location.pathname === "/" ? readSessionValue(selectionKey) : null) ?? this.defaultId;
    const profile = this.snapshot.profiles.find(item => item.id === id);
    if (!profile) { this.update({loading:false,error:"The backend referenced by this link is unavailable. Choose a backend in Settings."}); return; }
    try {
      const active = await this.prepare(profile);
      if(this.ended){active.dispose();return;}
      // Resource hrefs must carry even a tab-restored selection before modules render.
      const selectedUrl = new URL(window.location.href);
      selectedUrl.searchParams.set("backend",profile.id);
      window.history.replaceState(window.history.state,"",`${selectedUrl.pathname}${selectedUrl.search}${selectedUrl.hash}`);
      this.update({active,loading:false});
    }
    catch (error) {
      if(this.ended)return;
      const active = new PreparedBackend(profile,null,anonymousAuthSession);
      active.discoveryError = connectionError(error);
      this.update({active,loading:false,error:active.discoveryError});
    }
    const pending = readSessionValue(pendingKey);
    if (pending && query.has("backendConnect")) {
      try {
        sessionStorage.removeItem(pendingKey);
        const saved = JSON.parse(pending) as {id:string;baseUrl:string;time:number};
        const target = this.snapshot.profiles.find(item => item.id === saved.id && item.baseUrl === saved.baseUrl);
        if (target && query.get("backendConnect") === target.id && Date.now()-saved.time < 10*60_000) await this.connect(target.id,true);
      } catch { this.update({error:"The saved sign-in could not be resumed. Choose the backend again to connect."}); }
    }
  }
  private async prepare(profile:StudioBackendProfile,operation=this.operation): Promise<PreparedBackend> {
    this.assertActive();
    const auth = profile.authenticationProfile ? this.config.backends?.authenticationProfiles?.[profile.authenticationProfile] : undefined;
    if (profile.authenticationProfile && !auth) throw new Error("This profile references an unknown authentication profile.");
    const original = canonicalBackendUrl(this.config.backendBaseUrl ?? "");
    let manager: AuthProviderManager | null = profile.baseUrl === original ? this.hostManager : null;
    let identity = manager ? manager.getSession() : anonymousAuthSession;
    if (!manager && auth?.enabled !== true) {
      const anonymous = new PreparedBackend(profile,null,anonymousAuthSession);
      try { await anonymous.refreshCapabilities(); return anonymous; }
      catch (error) { anonymous.dispose(); if (!(error instanceof StudioHttpError && error.status === 401) || auth?.enabled === false) throw error; }
    }
    if (!manager) {
      const baseUrl = profile.baseUrl;
      manager = createBackendAuthProviderManager({baseUrl,tokenEndpoint:auth?.tokenEndpoint,refreshEndpoint:auth?.refreshEndpoint,shellRelative:true});
      identity = await manager.initialize();
      this.assertActive();
    }
    if (manager && identity.status !== "authenticated") {
      if (operation === this.operation) {this.signInCandidate = {profile,manager};this.update({signInProfile:profile.id});}
      throw new Error("Sign in to this backend before connecting.");
    }
    const prepared = new PreparedBackend(profile,manager,identity);
    try { await prepared.refreshCapabilities(); return prepared; }
    catch (error) { prepared.dispose(); throw error; }
  }
  private assertCanSwitch() {
    this.assertActive();
    if (this.snapshot.active?.pendingWrites) throw new Error("Wait for backend changes to finish before switching.");
  }
  async connect(id:string,signInReturn=false) {
    if (this.snapshot.busy) return;
    const profile = this.snapshot.profiles.find(item => item.id === id);
    if (!profile) { this.update({error:"This backend profile is no longer available."}); return; }
    const operation = ++this.operation;
    const previous = this.snapshot.active;
    const from = window.location.href;
    const current = () => operation === this.operation && previous === this.snapshot.active
      && this.snapshot.profiles.includes(profile) && window.location.href === from;
    this.signInCandidate = null;
    this.update({busy:true,error:null,signInProfile:null});
    let candidate: PreparedBackend | null = null;
    try {
      this.assertCanSwitch();
      if (profile.environment === "Production" && !signInReturn) {
        const confirmed = await this.dialogs.confirm({title:"Connect to production?",message:`Connect to production backend “${profile.name}”?`,confirmLabel:"Connect"});
        if (!confirmed || !current()) return;
        this.assertCanSwitch();
      }
      candidate = await this.prepare(profile,operation);
      if (!current()) return;
      this.assertCanSwitch();
      const approved = await reviewStudioNavigation(window.location.pathname + window.location.search + window.location.hash,"/settings/backends");
      if (!approved || !current()) return;
      this.assertCanSwitch();
      // A beforeunload prompt may cancel location.assign. End the old lifetime only once the document leaves.
      window.addEventListener("pagehide",() => {if (!previous?.pendingWrites) previous?.dispose();},{once:true});
      try {sessionStorage.setItem(selectionKey,profile.id);} catch { /* Selection remains explicit in the committed URL. */ }
      this.commitNavigation(`/?backend=${encodeURIComponent(profile.id)}`);
    } catch (error) { if (operation === this.operation) this.update({error:connectionError(error)}); }
    finally { if (candidate && !candidate.disposed) candidate.dispose(); if (operation === this.operation) this.update({busy:false}); }
  }
  cancelConnection() { this.operation++; this.signInCandidate = null; this.update({busy:false,signInProfile:null}); }
  async signIn() {
    const candidate = this.signInCandidate;
    if (!candidate || this.snapshot.busy) return;
    const operation = this.operation;
    const previous = this.snapshot.active;
    const from = window.location.href;
    this.update({busy:true,error:null});
    try {
      this.assertCanSwitch();
      const approved = await reviewStudioNavigation(window.location.pathname + window.location.search + window.location.hash,"/settings/backends");
      if (!approved || candidate !== this.signInCandidate || previous !== this.snapshot.active || window.location.href !== from) return;
      this.assertCanSwitch();
      sessionStorage.setItem(pendingKey,JSON.stringify({id:candidate.profile.id,baseUrl:candidate.profile.baseUrl,time:Date.now()}));
      const url = new URL("/settings/backends",window.location.origin);
      if (previous) url.searchParams.set("backend",previous.profile.id);
      url.searchParams.set("backendConnect",candidate.profile.id);
      await candidate.manager.login({returnUrl:url.toString()});
    } catch (error) {
      if (operation === this.operation) this.update({error:connectionError(error)});
    } finally {
      if (operation === this.operation) this.update({busy:false});
    }
  }
  async inspect(id:string) {
    const profile = this.snapshot.profiles.find(item => item.id === id);
    if (!profile) throw new Error("This backend profile is unavailable.");
    this.update({error:null});
    if (profile.id === this.snapshot.active?.profile.id && !this.snapshot.active.disposed) {
      const active = this.snapshot.active;
      try {return await active.refreshCapabilities();}
      finally {
        if (this.snapshot.active === active) this.update({active});
        window.dispatchEvent(new CustomEvent(studioBackendCapabilitiesChangedEvent,{detail:{key:active.key,refreshed:true}}));
      }
    }
    const candidate = await this.prepare(profile);
    const capabilities = candidate.capabilities!;
    candidate.dispose();
    return capabilities;
  }
  /** Applies the change to what is stored now, so that it keeps what another browser tab changed meanwhile. */
  private async changeProfiles(change:(personal:StudioBackendProfile[]) => StudioBackendProfile[]) {
    try { await this.loadPersonal(); await this.storePersonal(change(this.personal)); }
    catch (error) {
      // The stored profiles were read first, so a backend that was deleted somewhere else leaves the list.
      this.update({profiles:[...this.configured,...this.personal]});
      throw new Error(profileStoreError(error),{cause:error});
    }
  }
  private async storePersonal(profiles:StudioBackendProfile[]) {
    this.assertActive();
    if (!this.allowPersonal) throw new Error("Your Studio host doesn't allow backends of your own.");
    const personal = validatePersonalProfiles(profiles.map(metadata));
    if (personal.some(item => this.configured.some(configured => configured.id === item.id))) throw new Error("A configuration-managed backend cannot be replaced.");
    const value = {profiles:personal.map(metadata)};
    if (this.hostIdentity.status !== "authenticated") {
      const revision = backendConnectionNonce();
      localStorage.setItem(this.localKey,JSON.stringify({...value,revision}));
      this.revision = revision;
    } else {
      const document = await this.hostContext.http.putJson<{revision:string}>(this.config.profileApiPath,{schemaVersion:1,value},{signal:this.abort.signal,headers:this.revision ? {"If-Match":`"${this.revision}"`} : {"If-None-Match":"*"}});
      this.assertActive();
      this.revision = document.revision;
    }
    this.personal = personal;
    // An earlier connection error may be about the values that just changed.
    this.update({profiles:[...this.configured,...personal],error:null,profileError:null});
  }
  async create(profile:StudioBackendProfile) {
    await this.changeProfiles(personal => [...personal,profile]);
  }
  /** Takes only what the user changed, so that it can't undo what another browser tab changed on the same backend. */
  async change(id:string,changes:Partial<StudioBackendProfile>) {
    if (changes.baseUrl !== undefined && id === this.snapshot.active?.profile.id) throw new Error("Connect to another backend before you change this address.");
    await this.changeProfiles(personal => {
      if (!personal.some(item => item.id === id)) throw new Error("It was deleted somewhere else.");
      return personal.map(item => item.id === id ? {...item,...changes} : item);
    });
  }
  async remove(id:string) {
    if (this.snapshot.active?.profile.id === id) throw new Error("Connect to another backend first.");
    if (this.configured.some(item => item.id === id)) throw new Error("This backend is managed in Studio configuration.");
    await this.changeProfiles(personal => personal.filter(item => item.id !== id));
  }
  qualifyPath(path:string) {
    this.assertActive();
    const url = new URL(path,window.location.origin);
    if (url.origin !== window.location.origin) throw new Error("Studio navigation must stay on the Studio host.");
    const target=url.searchParams.get("backend");
    const active=this.snapshot.active?.profile.id;
    if (target && active && target !== active) {
      this.update({error:"This link targets another backend. Connect to that backend before opening the resource."});
      return null;
    }
    if (active) url.searchParams.set("backend",active);
    return `${url.pathname}${url.search}${url.hash}`;
  }
}
