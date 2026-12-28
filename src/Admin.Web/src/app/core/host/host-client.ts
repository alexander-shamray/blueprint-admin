import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of, throwError } from 'rxjs';
import { Workspace } from '../../workspace/workspace-types';
import {
  ApiCatalogView,
  ConfigView,
  ManifestView,
  DeadLetterInspection,
  DeadLetterPlan,
  DeadLetterVerb,
  BindingsView,
  PlatformMapView,
  ExchangesView,
  HoldersView,
  Identity,
  JobSummary,
  DoctorView,
  LeaseRequest,
  LeaseState,
  LeaseView,
  JobView,
  MailListView,
  MailMessageRead,
  PermissionsView,
  ProjectionPlan,
  ProductImageUploadRequest,
  ProxyRequest,
  ProxyResult,
  QueuesView,
  RealmUserView,
  RunbookCatalogue,
  RunbookText,
  ReviewFlagView,
  StackView,
  StressChoice,
  AlertStripView,
  TelemetryHealthView,
  OutboxView,
  TokenClockView,
  TokenView,
  TraceView,
  TranscriptView,
} from './host-types';

/** Every call the SPA makes; there is no other origin (spec §3, §7). */
@Injectable({ providedIn: 'root' })
export class HostClient {
  private readonly http = inject(HttpClient);

  config(): Observable<ConfigView> {
    return this.http.get<ConfigView>('/api/config');
  }

  manifest(): Observable<ManifestView> {
    return this.http.get<ManifestView>(MANIFEST_URL);
  }

  stack(): Observable<StackView> {
    return this.http.get<StackView>('/api/stack');
  }

  backendUp(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/backend/up', null);
  }

  backendDown(wipeVolumes: boolean, confirm?: string): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/backend/down', { wipeVolumes, confirm });
  }

  /** Down with volumes, up, and the readiness wait, as one job. Takes the same typed confirmation as a wipe. */
  backendReset(confirm: string): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/backend/reset', { confirm });
  }

  frontendStart(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/frontend/start', null);
  }

  frontendStop(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/frontend/stop', null);
  }

  /** The backend's SLO run as one job (spec §5.3), or the run still going. */
  loadRunStart(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/load-run', null);
  }

  /** Ends the run going at the step it is in; 409 when none is going. */
  loadRunStop(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/load-run/stop', null);
  }

  /** The backend's stress run as one job (spec §5.3), or the run still going; 409 while a Compose job or the load run goes. */
  stressRunStart(choice: StressChoice): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/stress-run', choice);
  }

  /** Ends the stress run going at the step it is in; 409 when none is going. */
  stressRunStop(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/stress-run/stop', null);
  }

  lease(): Observable<LeaseState> {
    return this.http.get<LeaseState>('/api/stack/lease');
  }

  leaseAcquire(request: LeaseRequest): Observable<LeaseView> {
    return this.http.post<LeaseView>('/api/stack/lease', request);
  }

  /** One more change taken while a lease is held, for a cause that needs the stack as it is before the change (spec §5.3). */
  leaseAddChange(change: string): Observable<LeaseView> {
    return this.http.post<LeaseView>('/api/stack/lease/changes', { change });
  }

  leaseRestore(): Observable<LeaseState> {
    return this.http.post<LeaseState>('/api/stack/lease/restore', null);
  }

  /** The lines Ordering logged when it flagged the order for review, read from Loki by the host (spec §5.3). */
  reviewFlags(orderId: string, window = '30m'): Observable<ReviewFlagView> {
    return this.http.get<ReviewFlagView>(`/api/review/${encodeURIComponent(orderId)}`, { params: { window } });
  }

  /** A Scenario export, scrubbed by the host: the page writes the document, the scrubber has the last word (spec §5.13). */
  scenarioExport(markdown: string): Observable<string> {
    return this.http.post('/api/scenario/export', { markdown }, { responseType: 'text' });
  }

  frontendDeviceBuild(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/stack/frontend/device-build', null);
  }

  frontendDeviceReads(): Observable<DoctorView> {
    return this.http.get<DoctorView>('/api/stack/frontend/device-reads');
  }

  followLogs(services: string[]): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/logs/follow', { services });
  }

  /** Ends the follow job `jobId`; the host leaves a job that is no longer its current follow alone (spec §5.10). */
  stopFollow(jobId: string): Observable<void> {
    return this.http.post<void>(`/api/logs/follow/${encodeURIComponent(jobId)}/stop`, null);
  }

  identityUsers(): Observable<RealmUserView[]> {
    return this.http.get<RealmUserView[]>('/api/identity/users');
  }

  /** Reads the token the host holds for the identity without minting one, and never the token itself. */
  tokenClock(identity: Identity): Observable<TokenClockView> {
    return this.http.post<TokenClockView>('/api/identity/clock', identity);
  }

  token(identity: Identity): Observable<TokenView> {
    return this.http.post<TokenView>('/api/identity/token', identity);
  }

  operations(): Observable<ApiCatalogView> {
    return this.http.get<ApiCatalogView>('/api/catalog/operations');
  }

  reloadOperations(): Observable<ApiCatalogView> {
    return this.http.post<ApiCatalogView>('/api/catalog/reload', null);
  }

  /** Makes the service's last fetched document the baseline its changes are read against; answers the reloaded catalog. */
  acceptBaseline(service: string, document: string | null): Observable<ApiCatalogView> {
    return this.http.post<ApiCatalogView>(`/api/catalog/baseline/${encodeURIComponent(service)}`, { document });
  }

  proxy(request: ProxyRequest): Observable<ProxyResult> {
    return this.http.post<ProxyResult>('/api/proxy', request);
  }

  /** The image's bytes to the pre-signed URL the BFF issued: the one call the proxy cannot carry, because its body is text. */
  uploadProductImage(request: ProductImageUploadRequest): Observable<ProxyResult> {
    return this.http.post<ProxyResult>('/api/product-images/upload', request);
  }

  /** The holders an erasure request waits on, each with its queue's depth. The request itself goes through `proxy`. */
  erasureHolders(): Observable<HoldersView> {
    return this.http.get<HoldersView>('/api/erasure/holders');
  }

  /** What the mail sink holds, newest first, each message with its correlation id where it carries one. */
  mailMessages(): Observable<MailListView> {
    return this.http.get<MailListView>('/api/mail/messages');
  }

  /** One message's body. Opening it marks it read in the sink, as the sink's own UI does. */
  mailMessage(id: string): Observable<MailMessageRead> {
    return this.http.get<MailMessageRead>(`/api/mail/messages/${encodeURIComponent(id)}`);
  }

  platformMap(): Observable<PlatformMapView> {
    return this.http.get<PlatformMapView>('/api/platform/map');
  }

  brokerQueues(): Observable<QueuesView> {
    return this.http.get<QueuesView>('/api/broker/queues');
  }

  brokerExchanges(): Observable<ExchangesView> {
    return this.http.get<ExchangesView>('/api/broker/exchanges');
  }

  brokerBindings(): Observable<BindingsView> {
    return this.http.get<BindingsView>('/api/broker/bindings');
  }

  brokerPermissions(): Observable<PermissionsView> {
    return this.http.get<PermissionsView>('/api/broker/permissions');
  }

  /** What to say before either projection button is pressed: the queue, the typed confirmation, the tool's limits. */
  projectionPlan(): Observable<ProjectionPlan> {
    return this.http.get<ProjectionPlan>('/api/broker/projection');
  }

  /** The BFF projection repaired: the tool with no argument, nothing deleted. */
  projectionRepair(): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/broker/projection/repair', null);
  }

  /** The BFF projection rebuilt: stop the BFF, the tool with `--reset`, start it again. Takes the typed confirmation. */
  projectionRebuild(confirm: string): Observable<JobSummary> {
    return this.http.post<JobSummary>('/api/broker/projection/rebuild', { confirm });
  }

  /** What to say before a dead letter is read or moved: the typed confirmation, the read's limit, the record directory. */
  deadLetterPlan(): Observable<DeadLetterPlan> {
    return this.http.get<DeadLetterPlan>('/api/broker/dead-letters');
  }

  /** A parked queue's messages, read by the backend's tool and put back, flagged redelivered. */
  deadLetters(queue: string): Observable<DeadLetterInspection> {
    return this.http.post<DeadLetterInspection>(`/api/broker/dead-letters/${encodeURIComponent(queue)}/inspect`, null);
  }

  /** A replay or discard of the named messages: a dry run, or with `confirm` the real run, as one job. */
  deadLetterMove(
    queue: string,
    verb: DeadLetterVerb,
    messageIds: string[],
    confirm: string | null,
  ): Observable<JobSummary> {
    return this.http.post<JobSummary>(`/api/broker/dead-letters/${encodeURIComponent(queue)}/${verb}`, {
      messageIds,
      execute: confirm !== null,
      confirm,
    });
  }

  trace(correlationId: string, window?: string): Observable<TraceView> {
    const params = window ? new HttpParams().set('window', window) : undefined;
    return this.http.get<TraceView>(`/api/trace/${encodeURIComponent(correlationId)}`, { params });
  }

  telemetryHealth(): Observable<TelemetryHealthView> {
    return this.http.get<TelemetryHealthView>('/api/telemetry/health');
  }

  telemetryOutbox(): Observable<OutboxView> {
    return this.http.get<OutboxView>('/api/telemetry/outbox');
  }

  telemetryAlerts(): Observable<AlertStripView> {
    return this.http.get<AlertStripView>('/api/telemetry/alerts');
  }

  doctor(): Observable<DoctorView> {
    return this.http.get<DoctorView>('/api/stack/doctor');
  }

  /** What the operator did this session; the host keeps it in memory and scrubs it (spec §5.11). */
  transcript(): Observable<TranscriptView> {
    return this.http.get<TranscriptView>('/api/transcript');
  }

  /** The same transcript as a bash script, rendered and scrubbed by the host rather than here. */
  transcriptScript(after?: number): Observable<string> {
    const params: Record<string, number> = after === undefined ? {} : { after };
    return this.http.get('/api/transcript/script', { params, responseType: 'text' });
  }

  /** Every runbook in the backend clone, with the phases its script causes; read from the clone each time. */
  runbooks(): Observable<RunbookCatalogue> {
    return this.http.get<RunbookCatalogue>('/api/runbooks');
  }

  /** One runbook's Markdown, read from the backend clone and never kept here. */
  runbookText(name: string): Observable<RunbookText> {
    return this.http.get<RunbookText>(`/api/runbooks/${encodeURIComponent(name)}`);
  }

  /** The tool's `--cause` for a runbook's phase (the first when `phase` is null), with the confirmation that phase takes. */
  runbookCause(name: string, phase: string | null, confirm: string | null): Observable<JobSummary> {
    return this.http.post<JobSummary>(`/api/runbooks/${encodeURIComponent(name)}/cause`, { phase, confirm });
  }

  /** The tool's `--restore`: puts the stack back, safe twice; it returns when the stack is back, not when the alert has cleared. */
  runbookRestore(name: string): Observable<JobSummary> {
    return this.http.post<JobSummary>(`/api/runbooks/${encodeURIComponent(name)}/restore`, null);
  }

  jobs(): Observable<JobSummary[]> {
    return this.http.get<JobSummary[]>('/api/jobs');
  }

  job(id: string): Observable<JobView> {
    return this.http.get<JobView>(`/api/jobs/${encodeURIComponent(id)}`);
  }

  /**
   * The saved workspace, or the default when none is saved, with the etag a save must name (widget-workspace §6.2).
   * `keptAside` is where the host moved a file it could not use, on the one read that moved it; a file a newer console
   * wrote is a 409 error instead, and stays where it is (§6.3).
   */
  workspace(): Observable<WorkspaceRead & { keptAside: string | null }> {
    return this.http.get<Workspace>('/api/workspace', { observe: 'response' }).pipe(
      map((r) => {
        const aside = r.headers.get('Workspace-Kept-Aside');
        return {
          workspace: r.body as Workspace,
          etag: r.headers.get('ETag') ?? '',
          keptAside: aside === null ? null : decodeURIComponent(aside),
        };
      }),
    );
  }

  /**
   * Replaces the saved workspace with an exported document, validated as a save is. The answer is the workspace now
   * saved, with its etag; a document that fails the schema is a 400 error whose `detail` says why.
   */
  importWorkspace(document: unknown): Observable<WorkspaceRead> {
    return this.http
      .post<Workspace>('/api/workspace/import', document, { observe: 'response' })
      .pipe(map((r) => ({ workspace: r.body as Workspace, etag: r.headers.get('ETag') ?? '' })));
  }

  /**
   * Saves a whole workspace over the one `etag` names. A 412 is an answer, not a failure: another tab saved first,
   * and the body is what it saved, with its etag. Anything else (400, 413, 500, no host) is an error. With
   * `keepalive` the request outlives the page that sent it, which a browser allows only a small body.
   */
  saveWorkspace(workspace: Workspace, etag: string, keepalive = false): Observable<WorkspaceSave> {
    return this.http
      .put<Workspace>('/api/workspace', workspace, { observe: 'response', headers: { 'If-Match': etag }, keepalive })
      .pipe(
        map((r): WorkspaceSave => ({ kind: 'saved', etag: r.headers.get('ETag') ?? '' })),
        catchError((e: unknown) =>
          e instanceof HttpErrorResponse && e.status === 412
            ? of<WorkspaceSave>({ kind: 'stale', workspace: e.error as Workspace, etag: e.headers.get('ETag') ?? '' })
            : throwError(() => e),
        ),
      );
  }
}

/** The adopter manifest's read (adopter manifest design §7), which the shell's refused-manifest notice links. */
export const MANIFEST_URL = '/api/manifest';

/** Where the saved workspace downloads from: a link, not a call, so the browser saves the file the host names. */
export const WORKSPACE_EXPORT_URL = '/api/workspace/export';

export interface WorkspaceRead {
  workspace: Workspace;
  etag: string;
}

export type WorkspaceSave = { kind: 'saved'; etag: string } | { kind: 'stale'; workspace: Workspace; etag: string };
