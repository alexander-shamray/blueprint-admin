import {
  AssistantClient,
  AssistantConversation,
  AssistantStatus,
  CatalogueEntry,
  ClientToolRegistry,
  ConversationState,
  EMPTY_CONVERSATION,
  IdStore,
  OpenConversation,
} from '@alexander-shamray/blueprint-assistant';
import { DOCUMENT } from '@angular/common';
import { DestroyRef, Injectable, LOCALE_ID, computed, effect, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { HostClient } from '../core/host/host-client';
import { TraceFollow } from '../features/trace/trace-follow';
import { SCREENS } from '../screens';
import { builtInScreensHolding, builtInWidgets, widgetsOf } from '../workspace/built-in-pages';
import { WIDGETS } from '../workspace/widgets';
import { RunningWork } from '../workspace/running-work';
import { WorkspaceService } from '../workspace/workspace-service';
import { highlightWidget } from './highlight';
import { CORRELATION_ID, findWidgetType, registerWorkspaceTools } from './workspace-tools';

/** Where the tab keeps its conversation's id, so a reload (a language switch among them) resumes it (§5.5). */
export const CONVERSATION_KEY = 'admin.assistant.conversation';

/** Where a widget type is found when no built-in page holds it. */
const ADD_WIDGET = 'on no built-in page: add it to a page with Add widget in the layout editor';

/** The prefix of a widget type's catalogue id, so it never meets a screen's. */
export const WIDGET_ID_PREFIX = 'widget:';

/**
 * The catalogue the assistant explains (§6.1): each screen, then each widget type, with its label as shown, where it
 * lives and its `help`. A screen's `help` is from `SCREENS` and names the widgets its page holds; a widget's is its own,
 * from `WIDGETS`, and its place is the built-in pages that hold it.
 */
export function catalogue(): CatalogueEntry[] {
  const screens = SCREENS.map((s) => ({ id: s.path, label: s.label, where: `/${s.path}`, help: s.help }));
  const widgets = WIDGETS.map((w) => {
    const holding = builtInScreensHolding(w.type);
    return {
      id: `${WIDGET_ID_PREFIX}${w.type}`,
      label: w.title,
      where: holding.length === 0 ? ADD_WIDGET : holding.map((path) => `/${path}`).join(', '),
      help: w.help,
    };
  });
  return [...screens, ...widgets];
}

/** Where the browser keeps the providers whose notice the operator accepted (§10): a JSON list of provider ids. */
export const ACKNOWLEDGED_KEY = 'admin.assistant.acknowledged';

/** The provider that sends nothing out of the console, so it needs no notice: `AssistantOptions.Fake` on the host. */
const LOCAL_PROVIDER = 'fake';

/** Where the tab keeps the realm user the operator pinned for the assistant's platform reads (§6.5); absent is automatic. */
export const IDENTITY_KEY = 'admin.assistant.identity';

/** Where the tab keeps the ids of the offered widgets the operator added (`propose_widget`, §6.4). */
export const ADDED_KEY = 'admin.assistant.added';

const MAX_ADDED = 100;

/** Where the browser keeps whether the operator pinned the side panel, so it opens with every load; absent is unpinned. */
export const PANEL_PINNED_KEY = 'admin.assistant.panelPinned';

function storedPanelPinned(): boolean {
  try {
    return localStorage.getItem(PANEL_PINNED_KEY) === 'true';
  } catch {
    return false;
  }
}

function storedAdded(): string[] {
  try {
    const stored: unknown = JSON.parse(sessionStorage.getItem(ADDED_KEY) ?? '[]');
    return Array.isArray(stored) ? stored.filter((id): id is string => typeof id === 'string') : [];
  } catch {
    return [];
  }
}

function pinnedIdentity(): string | null {
  try {
    return sessionStorage.getItem(IDENTITY_KEY);
  } catch {
    return null;
  }
}

function acknowledgedProviders(): string[] {
  try {
    const stored: unknown = JSON.parse(localStorage.getItem(ACKNOWLEDGED_KEY) ?? '[]');
    return Array.isArray(stored) ? stored.filter((p): p is string => typeof p === 'string') : [];
  } catch {
    return [];
  }
}

const tabStore: IdStore = {
  get: () => {
    try {
      return sessionStorage.getItem(CONVERSATION_KEY);
    } catch {
      return null;
    }
  },
  set: (id) => {
    try {
      if (id) sessionStorage.setItem(CONVERSATION_KEY, id);
      else sessionStorage.removeItem(CONVERSATION_KEY);
    } catch {
      // A tab that cannot store keeps its conversation until it reloads.
    }
  },
};

/**
 * The console's one assistant conversation per tab (AI assistant design §2), held app-wide: the shell's panel is a view
 * of it. The status is read once at startup; off, nothing else of the assistant runs (§9.1). The client tools it
 * offers route the SPA and nothing else (§6.4).
 */
@Injectable({ providedIn: 'root' })
export class AssistantService {
  private readonly router = inject(Router);
  private readonly locale = inject(LOCALE_ID);
  private readonly workspace = inject(WorkspaceService);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject(HostClient);
  private readonly traceFollow = inject(TraceFollow);
  private readonly runningWork = inject(RunningWork);
  /** Over `fetch` and the browser's EventSource, not the package's `HttpClient` transport: the host has no login. */
  private readonly client = new AssistantClient('/api/assistant', (input, init) => fetch(input, init));
  private readonly tools = new ClientToolRegistry();
  private readonly conversation: AssistantConversation;
  /** Where the running turn was asked from: the running-work indicator links back to it. */
  private readonly askedFrom = signal('/');

  readonly status = signal<AssistantStatus | null>(null);
  readonly enabled = computed(() => this.status()?.enabled === true);
  readonly panelOpen = signal(false);
  /** Pinned, the side panel opens with every load of the console in this browser, until it is unpinned or closed. */
  readonly panelPinned = signal(storedPanelPinned());

  /** How many Assistant widgets are showing, each a view of this conversation as the side panel is. */
  private readonly widgets = signal(0);
  readonly state = signal<ConversationState>(EMPTY_CONVERSATION);

  private readonly acknowledged = signal<string[]>(acknowledgedProviders());

  /**
   * The realm user the platform reads are made as (§6.5), or null for the host's choice by each route's policy. Kept for
   * the tab, and sent as `hostOptions.identity` with every turn.
   */
  readonly identity = signal<string | null>(pinnedIdentity());

  /**
   * The tool calls whose offered widget the operator added, kept for the tab: the conversation is redrawn from the host
   * after a reload, and an offer already taken must not be offered again.
   */
  readonly added = signal<string[]>(storedAdded());

  /** The realm users the console can read as: usernames only, from the host, loaded when the panel first shows. */
  readonly users = signal<string[]>([]);

  /**
   * The first message of a browser waits on a one-time notice that questions and the console data the assistant reads
   * go to the provider (§10). A provider that sends nothing out needs none, and an unknown one is treated as sending.
   */
  readonly needsNotice = computed(() => {
    const status = this.status();
    return (
      status?.enabled === true &&
      status.provider !== null &&
      status.provider !== LOCAL_PROVIDER &&
      !this.acknowledged().includes(status.provider)
    );
  });

  constructor() {
    registerWorkspaceTools(this.tools, {
      pages: () => this.workspace.pages(),
      currentPage: () => this.workspace.currentPage(),
      widgetsOf: (page) => widgetsOf(page),
      // The router ignores a navigation to the address showing and resolves false; the page is open all the same.
      open: async (page) =>
        this.workspace.currentPageId() === page.id || (await this.router.navigate(this.workspace.pageLink(page.id))),
      highlight: (instanceId) => highlightWidget(this.document, instanceId),
    });
    this.conversation = new AssistantConversation(
      this.client,
      this.tools,
      () => this.opening(),
      tabStore,
      (s) => this.state.set(s),
    );
    // Shown means the panel is open in a tab the operator can see (widget-workspace spec §4.3): a hidden tab holds no
    // stream for an idle conversation, though a running turn keeps its own.
    const tabVisible = signal(this.document.visibilityState !== 'hidden');
    this.document.addEventListener('visibilitychange', () =>
      tabVisible.set(this.document.visibilityState !== 'hidden'),
    );
    effect(() => this.conversation.setVisible((this.panelOpen() || this.widgets() > 0) && tabVisible()));
    // What shows a turn is the panel, not a page, so the item opens it; the link is where the question was asked.
    this.runningWork.report('assistant', () =>
      this.state().running
        ? { text: $localize`The assistant is answering`, link: this.askedFrom(), open: () => this.open() }
        : null,
    );
  }

  /** Reads the status once, and when the assistant is on, redraws the tab's conversation. */
  async load(): Promise<void> {
    const status = await this.client.status();
    this.status.set(status);
    if (!status?.enabled) return;
    if (this.panelPinned()) this.panelOpen.set(true);
    await this.conversation.resume();
  }

  /** An Assistant widget is showing, so the conversation's stream is wanted as it is while the panel is open; its destruction ends that. */
  show(destroyRef: DestroyRef): void {
    this.widgets.update((n) => n + 1);
    destroyRef.onDestroy(() => this.widgets.update((n) => n - 1));
  }

  toggle(): void {
    if (this.panelOpen()) this.close();
    else this.open();
  }

  /** Closing is the operator saying they want the panel out of the way, so it unpins it too: a pin would bring it back. */
  close(): void {
    this.panelOpen.set(false);
    this.storePanelPinned(false);
  }

  open(): void {
    if (this.enabled()) this.panelOpen.set(true);
  }

  /** Pinning opens the panel as well, since a pinned panel is an open one. */
  togglePanelPin(): void {
    if (!this.enabled()) return;
    const pinned = !this.panelPinned();
    this.storePanelPinned(pinned);
    if (pinned) this.panelOpen.set(true);
  }

  private storePanelPinned(pinned: boolean): void {
    if (this.panelPinned() === pinned) return;
    this.panelPinned.set(pinned);
    try {
      if (pinned) localStorage.setItem(PANEL_PINNED_KEY, 'true');
      else localStorage.removeItem(PANEL_PINNED_KEY);
    } catch {
      // A browser that cannot store keeps the pin until it reloads.
    }
  }

  /** The operator accepted that this provider is sent their questions; kept for the browser, per provider. */
  acknowledge(): void {
    const provider = this.status()?.provider;
    if (!provider || this.acknowledged().includes(provider)) return;
    const accepted = [...this.acknowledged(), provider];
    this.acknowledged.set(accepted);
    try {
      localStorage.setItem(ACKNOWLEDGED_KEY, JSON.stringify(accepted));
    } catch {
      // A browser that cannot store asks again at the next load.
    }
  }

  async send(text: string): Promise<void> {
    // The panel does not offer Send before the notice is accepted; this is the guard behind it.
    if (this.needsNotice()) return;
    this.askedFrom.set(this.router.url);
    return this.conversation.send(text, this.context(), this.locale, this.hostOptions());
  }

  /**
   * The operator's click on a proposed widget (`propose_widget`, §6.4): adds it to the page being shown by the workspace's
   * own add path, as the Add widget menu does. False when there is no such type, no page, or no room below the page's
   * last widget.
   */
  addProposed(type: string, callId: string): 'added' | 'no-room' | 'no-page' {
    const kind = findWidgetType(type);
    const pageId = this.workspace.currentPageId();
    if (!kind || !pageId) return 'no-page';
    const added = this.workspace.addWidget(pageId, {
      type: kind.type,
      cols: kind.defaultSize.cols,
      rows: kind.defaultSize.rows,
      config: structuredClone(kind.presets[0].config),
    });
    if (!added) return 'no-room';
    // As the Add widget menu does, once the widget is on the page: the layout editor opens so it can be moved.
    this.workspace.editing.set(true);
    this.rememberAdded(callId);
    return 'added';
  }

  /**
   * The operator's click on an offered correlation id (`follow_correlation`, §6.4): what a correlation-id link does,
   * re-pointing a following Trace or sequence widget, else opening the Trace page. The id is checked again here, since
   * the offer's arguments came from the model; false when it is not a correlation id.
   */
  followProposed(correlationId: string): boolean {
    if (!CORRELATION_ID.test(correlationId)) return false;
    this.traceFollow.open(correlationId);
    return true;
  }

  private rememberAdded(callId: string): void {
    const added = [...this.added(), callId].slice(-MAX_ADDED);
    this.added.set(added);
    try {
      sessionStorage.setItem(ADDED_KEY, JSON.stringify(added));
    } catch {
      // A tab that cannot store forgets which offers it took when it reloads.
    }
  }

  /** Pins the realm user for the platform reads, or null to leave it to the host. */
  pin(username: string | null): void {
    this.identity.set(username);
    try {
      if (username) sessionStorage.setItem(IDENTITY_KEY, username);
      else sessionStorage.removeItem(IDENTITY_KEY);
    } catch {
      // A tab that cannot store keeps the choice until it reloads.
    }
  }

  /** The usernames the host offers; the last list is kept if the host does not answer. */
  loadUsers(): void {
    this.host.identityUsers().subscribe({
      next: (users) => {
        const names = users.map((u) => u.username);
        this.users.set(names);
        // A pin the host no longer lists would be refused by every read, behind a picker that shows nothing chosen.
        const pinned = this.identity();
        if (pinned !== null && !names.includes(pinned)) this.pin(null);
      },
      error: () => undefined,
    });
  }

  /**
   * An empty object, not null, when nothing is pinned: the host keeps a conversation's options from the turn before when a
   * turn sends none, so taking the pin off has to say so.
   */
  private hostOptions(): Record<string, unknown> {
    const identity = this.identity();
    const listed = this.users();
    // Once the host has named its users, a pin it does not list is not sent. Before that, or if it never answers, the pin
    // goes as it is and the host refuses an unknown name, saying so.
    return identity && (listed.length === 0 || listed.includes(identity)) ? { identity } : {};
  }

  cancel(): Promise<void> {
    return this.conversation.cancel();
  }

  startOver(): Promise<void> {
    // The offers of the conversation being left are gone with it, so their ids are not kept (and do not crowd out newer ones).
    this.added.set([]);
    try {
      sessionStorage.removeItem(ADDED_KEY);
    } catch {
      // A tab that cannot store keeps nothing.
    }
    return this.conversation.startOver();
  }

  private opening(): OpenConversation {
    return {
      client: { name: 'blueprint-admin', version: '1' },
      locale: this.locale,
      catalogue: catalogue(),
      clientTools: this.tools.descriptors(),
      hostOptions: this.hostOptions(),
    };
  }

  /** What the operator is looking at (§5.1): the page and the widgets on it, by type. */
  private context(): Record<string, unknown> {
    const page = this.workspace.currentPage();
    const widgets = page ? (page.widgets ?? (page.builtIn ? builtInWidgets(page.builtIn) : [])) : [];
    return { url: this.router.url, page: page?.title ?? null, widgets: widgets.map((w) => w.type) };
  }
}
