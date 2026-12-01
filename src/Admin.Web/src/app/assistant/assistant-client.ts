import { ClientToolRegistry } from './client-tools';
import {
  AssistantEvent,
  AssistantEvents,
  AssistantStatus,
  ClientToolResult,
  ConversationItem,
  ConversationOpened,
  ConversationView,
  EVENT_NAMES,
  OpenConversation,
  StartTurn,
} from './protocol';

/** The part of EventSource the client uses, so a test can stand in for it. */
export interface EventSourceLike {
  readonly readyState: number;
  addEventListener(type: string, listener: (event: MessageEvent) => void): void;
  close(): void;
}

/** A problem the host answered, its status and RFC 9457 title kept for the caller to word. */
export class AssistantProblem extends Error {
  constructor(
    readonly status: number,
    readonly title: string,
    readonly detail: string | null,
  ) {
    super(detail ?? title);
  }
}

/**
 * `/api/assistant` over fetch and EventSource (AI assistant design §5.1, §5.3). Framework-free, and shared in shape with
 * the platform's web client (§13): it knows the protocol and nothing of the console.
 */
export class AssistantClient {
  constructor(
    private readonly base = '/api/assistant',
    private readonly http: (input: string, init?: RequestInit) => Promise<Response> = (input, init) =>
      fetch(input, init),
    private readonly openStream: (url: string) => EventSourceLike = (url) => new EventSource(url),
  ) {}

  /** The status, or null when the host could not say (a host without the route, a network failure). */
  async status(): Promise<AssistantStatus | null> {
    try {
      const response = await this.http(this.base);
      return response.ok ? ((await response.json()) as AssistantStatus) : null;
    } catch {
      return null;
    }
  }

  async open(request: OpenConversation): Promise<string> {
    const response = await this.post('/conversations', request);
    return ((await response.json()) as ConversationOpened).id;
  }

  /** The conversation as the client shows it, or null when the host no longer holds it. */
  async read(id: string): Promise<ConversationView | null> {
    const response = await this.http(this.conversation(id));
    if (response.status === 404) return null;
    if (!response.ok) throw await problem(response);
    return (await response.json()) as ConversationView;
  }

  /** Starts a turn: `running` when one already runs (409), `gone` when the host no longer holds the conversation. */
  async send(id: string, turn: StartTurn): Promise<'started' | 'running' | 'gone'> {
    const response = await this.http(`${this.conversation(id)}/turns`, json('POST', turn));
    if (response.status === 409) return 'running';
    if (response.status === 404) return 'gone';
    if (!response.ok) throw await problem(response);
    return 'started';
  }

  async answer(id: string, result: ClientToolResult): Promise<void> {
    // A 404 is a call the host already gave up on (its timeout, a cancel); there is nothing left to tell it.
    // With a deadline: client calls are answered one after another, so one POST that hangs would hold the rest.
    const response = await this.http(`${this.conversation(id)}/tool-results`, {
      ...json('POST', result),
      signal: AbortSignal.timeout(POST_TIMEOUT_MS),
    });
    if (!response.ok && response.status !== 404) throw await problem(response);
  }

  async cancel(id: string): Promise<void> {
    // A 404 is a conversation the host no longer holds, so no turn of it is left to stop. With a deadline: a Stop that
    // hangs would otherwise show nothing.
    const response = await this.http(`${this.conversation(id)}/cancel`, {
      method: 'POST',
      signal: AbortSignal.timeout(POST_TIMEOUT_MS),
    });
    if (!response.ok && response.status !== 404) throw await problem(response);
  }

  async forget(id: string): Promise<void> {
    const response = await this.http(this.conversation(id), { method: 'DELETE' });
    if (!response.ok && response.status !== 404) throw await problem(response);
  }

  /**
   * Follows the conversation's events after `afterId`. EventSource reconnects on its own with Last-Event-ID; `onLost`
   * runs only once it has given up (the host answered 404 for a conversation it no longer holds). Returns the close.
   */
  follow(id: string, afterId: number, onEvent: (event: AssistantEvent) => void, onLost: () => void): () => void {
    const source = this.openStream(`${this.conversation(id)}/events?after=${afterId}`);
    for (const name of EVENT_NAMES) {
      source.addEventListener(name, (e: MessageEvent) => {
        // The protocol's `error` shares its name with EventSource's own, which a dropped connection fires with no
        // data; only an event the host sent carries any.
        if (typeof e.data !== 'string') return;
        let data: unknown;
        try {
          data = JSON.parse(e.data);
        } catch {
          // Skipped, not thrown: EventSource dispatches each frame alone, but another openStream may loop over a chunk's.
          return;
        }
        onEvent({ name, data, id: Number(e.lastEventId) } as AssistantEvent);
      });
    }
    source.addEventListener('error', () => {
      if (source.readyState === 2) onLost();
    });
    return () => source.close();
  }

  private conversation(id: string): string {
    return `${this.base}/conversations/${encodeURIComponent(id)}`;
  }

  private async post(path: string, body: unknown): Promise<Response> {
    const response = await this.http(`${this.base}${path}`, json('POST', body));
    if (!response.ok) throw await problem(response);
    return response;
  }
}

/** How long the host is given to take a client tool's answer or a Stop before the client gives up on that one POST. */
const POST_TIMEOUT_MS = 15_000;

function json(method: string, body: unknown): RequestInit {
  return { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) };
}

async function problem(response: Response): Promise<AssistantProblem> {
  try {
    const body = (await response.json()) as { title?: string; detail?: string };
    return new AssistantProblem(response.status, body.title ?? response.statusText, body.detail ?? null);
  } catch {
    return new AssistantProblem(response.status, response.statusText, null);
  }
}

/** What a client shows of its one conversation. */
export interface ConversationState {
  id: string | null;
  items: ConversationItem[];
  running: boolean;
  lastEventId: number;
  /** Why the last action failed, as a code the client words, with the host's detail when it gave one. */
  problem: {
    code: 'turn-running' | 'failed' | 'stop-failed' | 'unreadable' | 'provider' | 'gone';
    detail: string | null;
  } | null;
}

export const EMPTY_CONVERSATION: ConversationState = {
  id: null,
  items: [],
  running: false,
  lastEventId: 0,
  problem: null,
};

/** Where a client keeps its conversation's id between reloads of one tab (§5.5). */
export interface IdStore {
  get(): string | null;
  set(id: string | null): void;
}

/**
 * One conversation, as the client sees it (AI assistant design §2, §5.1): the items it shows, kept current from the
 * event stream, and the client tools a turn calls, run through the registry and answered. The stream is open while a
 * turn runs, so client calls are answered with nothing visible, and while something showing the conversation is
 * visible; an idle, hidden conversation holds no stream and no timer. After a reload it redraws from the conversation
 * read and follows on from that read's `lastEventId`. Framework-free; `onChange` hands each new state to the view.
 */
export class AssistantConversation {
  private state: ConversationState = EMPTY_CONVERSATION;
  private visible = false;
  private close: (() => void) | null = null;
  private readonly answered = new Set<string>();
  /** The client calls being run, one after another. */
  private running: Promise<unknown> = Promise.resolve();
  /** Counts messages sent and start overs, so a read begun before either never overwrites what followed. */
  private sends = 0;

  constructor(
    private readonly client: AssistantClient,
    private readonly tools: ClientToolRegistry,
    private readonly opening: () => OpenConversation,
    private readonly ids: IdStore,
    private readonly onChange: (state: ConversationState) => void,
  ) {}

  get current(): ConversationState {
    return this.state;
  }

  /** Redraws the tab's conversation, if the host still holds it, and follows it when a turn is still running. */
  async resume(): Promise<void> {
    const id = this.ids.get();
    if (!id) return;
    const sent = this.sends;
    let view: ConversationView | null = null;
    let failure: unknown = null;
    try {
      view = await this.client.read(id);
    } catch (e) {
      failure = e ?? new Error('read failed');
    }
    // A send since the read began makes its answer someone else's, whichever way it came back.
    if (sent !== this.sends) return;
    if (failure !== null) {
      // A 5xx or a dropped connection says nothing about the host's memory: the id stays for the next reload.
      this.update({
        ...this.state,
        problem: { code: 'unreadable', detail: failure instanceof Error ? failure.message : String(failure) },
      });
      return;
    }
    if (!view) {
      this.ids.set(null);
      return;
    }
    this.update({ id, items: view.items, running: view.running, lastEventId: view.lastEventId, problem: null });
    this.settleStream();
    // The stream follows on after the read, so a call emitted before the reload is answered from the read.
    for (const call of view.pendingCalls) this.run(call);
  }

  setVisible(visible: boolean): void {
    this.visible = visible;
    this.settleStream();
  }

  /** `hostOptions` ride with the turn (§5.1): the host's tools read them, here which realm user the platform reads are made as. */
  async send(
    text: string,
    context: Record<string, unknown> | null,
    locale: string,
    hostOptions: Record<string, unknown> | null = null,
  ): Promise<void> {
    if (this.state.running || text.trim() === '') return;
    const sent = ++this.sends;
    const items: ConversationItem[] = [...this.state.items, { kind: 'operator', text }];
    this.update({ ...this.state, items, running: true, problem: null });
    try {
      let id = this.state.id ?? (await this.openNew(sent));
      // A start over while the message waited drops it: nothing is sent, and the conversation opened for it is forgotten.
      if (id === null) return;
      this.settleStream();
      let outcome = await this.client.send(id, { text, context, locale, hostOptions });
      if (sent !== this.sends) return;
      if (outcome === 'gone') {
        // The host was restarted, or forgot the conversation: the same words go to a new one.
        this.stopStream();
        id = await this.openNew(sent);
        if (id === null) return;
        this.settleStream();
        outcome = await this.client.send(id, { text, context, locale, hostOptions });
        if (sent !== this.sends) return;
      }
      if (outcome === 'running') {
        this.update({
          ...this.state,
          items: this.state.items.slice(0, -1),
          problem: { code: 'turn-running', detail: null },
        });
      }
    } catch (e) {
      if (sent !== this.sends) return;
      this.update({
        ...this.state,
        running: false,
        problem: { code: 'failed', detail: e instanceof Error ? e.message : String(e) },
      });
      this.settleStream();
    }
  }

  /** Asks the host to end the running turn. It stays marked running until the host says it ended. */
  async cancel(): Promise<void> {
    const id = this.state.id;
    if (!id || !this.state.running) return;
    const sent = this.sends;
    // An earlier Stop's failure goes first, so the same failure again is shown anew.
    if (this.state.problem?.code === 'stop-failed') this.update({ ...this.state, problem: null });
    try {
      await this.client.cancel(id);
    } catch (e) {
      // A turn that ended, or was left, while the Stop was on its way has nothing left to stop.
      if (sent !== this.sends || id !== this.state.id || !this.state.running) return;
      this.update({
        ...this.state,
        problem: { code: 'stop-failed', detail: e instanceof Error ? e.message : String(e) },
      });
    }
  }

  /** Forgets the conversation here and on the host; the next message opens a new one. */
  async startOver(): Promise<void> {
    const id = this.state.id;
    this.sends++;
    this.stopStream();
    this.ids.set(null);
    this.answered.clear();
    this.update(EMPTY_CONVERSATION);
    if (id) await this.client.forget(id).catch(() => undefined);
  }

  /** Opens a conversation for the send numbered `sent`; null, the conversation forgotten, when a start over came first. */
  private async openNew(sent: number): Promise<string | null> {
    const id = await this.client.open(this.opening());
    if (sent !== this.sends) {
      await this.client.forget(id).catch(() => undefined);
      return null;
    }
    this.ids.set(id);
    this.update({ ...this.state, id, lastEventId: 0 });
    return id;
  }

  private settleStream(): void {
    const wanted = this.state.id !== null && (this.state.running || this.visible);
    if (wanted && !this.close && this.state.id) {
      this.close = this.client.follow(
        this.state.id,
        this.state.lastEventId,
        (e) => this.receive(e),
        () => void this.lost(),
      );
    } else if (!wanted) {
      this.stopStream();
    }
  }

  private stopStream(): void {
    this.close?.();
    this.close = null;
  }

  private receive(event: AssistantEvent): void {
    // A stream reopened after a read replays what that read already holds.
    if (event.id <= this.state.lastEventId) return;
    const items = [...this.state.items];
    let running = this.state.running;
    switch (event.name) {
      case 'text': {
        const last = items.at(-1);
        if (last?.kind === 'reply') items[items.length - 1] = { kind: 'reply', text: last.text + event.data.delta };
        else items.push({ kind: 'reply', text: event.data.delta });
        break;
      }
      case 'tool_started':
        items.push({ kind: 'tool', ...event.data, ok: null });
        break;
      case 'tool_finished': {
        const at = items.findIndex((i) => i.kind === 'tool' && i.callId === event.data.callId);
        const tool = items[at];
        if (tool?.kind === 'tool') items[at] = { ...tool, ok: event.data.ok };
        break;
      }
      case 'client_tool_call':
        this.run(event.data);
        break;
      case 'turn_ended':
        items.push({ kind: 'end', reason: event.data.reason, category: event.data.category });
        running = false;
        break;
      case 'error':
        this.update({ ...this.state, problem: { code: 'provider', detail: event.data.detail ?? event.data.title } });
        break;
    }
    this.update({ ...this.state, items, running, lastEventId: event.id });
    if (event.name === 'turn_ended') void this.settle();
  }

  private run(call: AssistantEvents['client_tool_call']): void {
    const id = this.state.id;
    if (!id || this.answered.has(call.callId)) return;
    this.answered.add(call.callId);
    const sent = this.sends;
    // One at a time, in the order they came: a round that opens a page and then points at a widget on it must not
    // start the second before the first has landed.
    this.running = this.running
      .then(() => {
        // A call that waited behind a slow one runs only if its turn is still the conversation's running turn: after a
        // cancel, a start over, or a new message since it was queued, it would navigate or offer a widget for a turn
        // nobody is waiting on.
        if (this.state.id !== id || !this.state.running || this.sends !== sent) return null;
        return this.tools.run(call.name, call.input);
      })
      .then((outcome) => (outcome ? this.client.answer(id, { callId: call.callId, ...outcome }) : undefined))
      .catch(() => undefined);
  }

  /** Once a turn ends, the read settles anything the stream missed (a ring overrun), then the stream closes if unwanted. */
  private async settle(): Promise<void> {
    const id = this.state.id;
    const sent = this.sends;
    const view = id ? await this.client.read(id).catch(() => null) : null;
    if (view && sent === this.sends && view.id === this.state.id && view.lastEventId >= this.state.lastEventId) {
      this.update({ ...this.state, items: view.items, running: view.running, lastEventId: view.lastEventId });
    }
    this.settleStream();
  }

  private async lost(): Promise<void> {
    this.stopStream();
    const id = this.state.id;
    const sent = this.sends;
    let view: ConversationView | null = null;
    let failure: unknown = null;
    if (id) {
      try {
        view = await this.client.read(id);
      } catch (e) {
        failure = e;
      }
    }
    // A send, a new conversation or a start-over since the read began makes its answer someone else's.
    if (sent !== this.sends || id !== this.state.id) return;
    if (failure !== null) {
      // A 5xx or a dropped connection is not the host forgetting: the id stays, and the stream stays closed until
      // something asks for it again.
      this.update({
        ...this.state,
        running: false,
        problem: { code: 'unreadable', detail: failure instanceof Error ? failure.message : String(failure) },
      });
      return;
    }
    if (view) {
      this.update({ ...this.state, items: view.items, running: view.running, lastEventId: view.lastEventId });
      this.settleStream();
      for (const call of view.pendingCalls) this.run(call);
      return;
    }
    this.ids.set(null);
    this.update({ ...this.state, id: null, running: false, lastEventId: 0, problem: { code: 'gone', detail: null } });
  }

  private update(state: ConversationState): void {
    // A failed Stop is news only while its turn runs, however the turn came to end.
    this.state = !state.running && state.problem?.code === 'stop-failed' ? { ...state, problem: null } : state;
    this.onChange(this.state);
  }
}
