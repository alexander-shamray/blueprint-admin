import { ConversationItem, StatusReason, TurnEndReason } from '@alexander-shamray/blueprint-assistant';
import { Component, ElementRef, computed, effect, inject, input, signal, viewChild } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { SCREENS } from '../screens';
import { MarkdownBlocks } from '../workspace/widgets/note/markdown-blocks';
import { AssistantService } from './assistant-service';
import { findWidgetType } from './workspace-tools';

/** Each end reason in the console's words; `done` says nothing, since the reply is the answer (§5.3, §5.4). */
export const END_REASON_TEXT: Record<TurnEndReason, string> = {
  done: '',
  max_steps: $localize`The assistant stopped: it reached its limit of tool calls for one question.`,
  budget: $localize`This conversation is as long as it can get. Start a new one to go on.`,
  cancelled: $localize`Stopped.`,
  refused: $localize`The assistant declined to answer that.`,
  error: $localize`The assistant failed to answer.`,
};

/** Each status reason in the console's words, for when the assistant is not available. */
export const STATUS_REASON_TEXT: Record<StatusReason, string> = {
  off: $localize`The assistant is turned off in the console's configuration.`,
  'no-credential': $localize`The assistant has no credential for its provider.`,
  unreachable: $localize`The assistant's provider cannot be reached.`,
};

/**
 * The host's read tools (§6.2) in the console's words. The host's `AdminReadTools` owns the tools; this is only how the
 * panel names a call to one, and a tool not listed here is still labelled, by its name.
 */
export const READ_TOOL_TEXT: Record<string, string> = {
  stack_status: $localize`Reading the stack`,
  firing_alerts: $localize`Reading the alerts`,
  queue_depths: $localize`Reading the queues`,
  recent_logs: $localize`Reading the log follow`,
  trace_summary: $localize`Reading a trace`,
  list_api_operations: $localize`Reading the API catalogue`,
  list_runbooks: $localize`Reading the runbooks`,
};

/** A tool call's label, by its name and the few args it carries, in the console's words (§5.3). */
export function toolLabel(name: string, args: Record<string, unknown>): string {
  if (name === 'open_screen') {
    const screen = SCREENS.find((s) => s.path === args['path']);
    return $localize`Opening ${screen?.label ?? String(args['path'])}:screen:`;
  }
  if (name === 'open_page') return $localize`Opening ${String(args['page'])}:page:`;
  if (name === 'highlight_widget') return $localize`Showing ${widgetName(args['widget'])}:widget:`;
  if (name === 'propose_widget') return $localize`Offering ${widgetName(args['type'])}:widget:`;
  if (name === 'follow_correlation') return $localize`Offering trace ${String(args['correlationId'])}:id:`;
  return Object.hasOwn(READ_TOOL_TEXT, name) ? READ_TOOL_TEXT[name] : $localize`Using ${name}:tool:`;
}

/** A widget type the model named, by its title as shown, else as it was named. */
function widgetName(value: unknown): string {
  const named = String(value);
  return findWidgetType(named)?.title ?? named;
}

/**
 * The shell's assistant panel (AI assistant design §2): a view of the tab's one conversation. It streams the reply as
 * it is written, its Markdown drawn as a note's is, labels each tool call, says plainly when a turn was refused or
 * stopped, and holds no timer: what keeps it current is the conversation's event stream, open while the panel shows or
 * a turn runs.
 */
@Component({
  selector: 'app-assistant-panel',
  imports: [MatButtonModule, MatIconModule, MarkdownBlocks],
  templateUrl: './assistant-panel.html',
  styleUrl: './assistant-panel.css',
})
export class AssistantPanel {
  readonly assistant = inject(AssistantService);
  /** In a widget rather than the side panel: it has no panel to close, and the widget's frame carries the title. */
  readonly embedded = input(false);
  /** What is being typed is this view's own: the conversation is shared between views, a half-written message is not. */
  readonly draft = signal('');
  private readonly messages = viewChild<ElementRef<HTMLElement>>('messages');

  readonly state = this.assistant.state;
  readonly provider = computed(() => this.assistant.status()?.provider ?? '');
  readonly items = computed(() => this.state().items.filter((i) => i.kind !== 'end' || i.reason !== 'done'));
  readonly problem = computed(() => {
    const problem = this.state().problem;
    if (!problem) return null;
    switch (problem.code) {
      case 'turn-running':
        return $localize`The assistant is still answering the last question.`;
      case 'stop-failed':
        return $localize`The answer was not stopped: ${problem.detail ?? ''}:reason:`;
      case 'gone':
        return $localize`The console no longer holds this conversation; the next message starts a new one.`;
      case 'unreachable':
        return $localize`The console could not read the conversation: ${problem.detail ?? ''}:reason:`;
      case 'provider':
        return $localize`The assistant's provider failed: ${problem.detail ?? ''}:reason:`;
      default:
        return $localize`The message was not sent: ${problem.detail ?? ''}:reason:`;
    }
  });

  constructor() {
    this.assistant.loadUsers();
    // Keeps the newest line in view as the reply streams in.
    effect(() => {
      this.state();
      const list = this.messages()?.nativeElement;
      if (list) queueMicrotask(() => (list.scrollTop = list.scrollHeight));
    });
  }

  label(item: ConversationItem & { kind: 'tool' }): string {
    return toolLabel(item.name, item.args);
  }

  /** Why an Add button the operator pressed added nothing, by the tool call that offered it; a press can be tried again. */
  private readonly refused = signal<Record<string, 'no-room' | 'no-page'>>({});

  /** Whether a tool call is an offer of a widget the operator can accept: a finished `propose_widget` that named a type. */
  proposes(item: ConversationItem & { kind: 'tool' }): boolean {
    return item.name === 'propose_widget' && item.ok === true;
  }

  /** An offer already taken: kept by the service for the tab, so it survives the reload that redraws the conversation. */
  taken(item: ConversationItem & { kind: 'tool' }): boolean {
    return this.assistant.added().includes(item.callId);
  }

  addLabel(item: ConversationItem & { kind: 'tool' }): string {
    const title = widgetName(item.args['type']);
    if (this.taken(item)) return $localize`Added ${title}:widget:`;
    switch (this.refused()[item.callId]) {
      case 'no-room':
        return $localize`No room on this page for ${title}:widget:`;
      case 'no-page':
        return $localize`Open a workspace page to add ${title}:widget:`;
      default:
        return $localize`Add ${title}:widget:`;
    }
  }

  /** The operator's click: the widget joins the page being shown, if there is one and it has room. */
  add(item: ConversationItem & { kind: 'tool' }): void {
    const outcome = this.assistant.addProposed(String(item.args['type']), item.callId);
    this.refused.update((r) => {
      const rest = Object.fromEntries(Object.entries(r).filter(([id]) => id !== item.callId));
      return outcome === 'added' ? rest : { ...rest, [item.callId]: outcome };
    });
  }

  /** Whether a tool call is an offer of a trace to follow: a finished `follow_correlation` whose id passed its check. */
  offersTrace(item: ConversationItem & { kind: 'tool' }): boolean {
    return item.name === 'follow_correlation' && item.ok === true;
  }

  followLabel(item: ConversationItem & { kind: 'tool' }): string {
    return $localize`Follow ${String(item.args['correlationId'])}:id:`;
  }

  /** The operator's click: only now is the id followed, as a correlation-id link in the console would be (#622). */
  follow(item: ConversationItem & { kind: 'tool' }): void {
    this.assistant.followProposed(String(item.args['correlationId']));
  }

  endText(item: ConversationItem & { kind: 'end' }): string {
    return END_REASON_TEXT[item.reason];
  }

  /** The picker's choice; the empty option is the host's own choice by each route's permission. */
  pin(username: string): void {
    this.assistant.pin(username === '' ? null : username);
  }

  async send(): Promise<void> {
    const text = this.draft().trim();
    if (!text || this.state().running || this.assistant.needsNotice()) return;
    this.draft.set('');
    await this.assistant.send(text);
    const code = this.state().problem?.code;
    // Not sent, so it goes back in the box, unless another message is being typed there by now.
    if ((code === 'failed' || code === 'turn-running') && this.draft() === '') this.draft.set(text);
  }

  onKey(event: KeyboardEvent): void {
    // The Enter that commits an input method's composition belongs to the composition.
    if (event.isComposing) return;
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      void this.send();
    }
  }
}
