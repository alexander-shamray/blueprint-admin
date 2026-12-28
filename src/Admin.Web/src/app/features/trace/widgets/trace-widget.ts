import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { PHONE_VIEW } from '../../../core/phone/phone-view';
import { TraceEvent, TraceEventKind } from '../../../core/host/host-types';
import { eventKey } from '../trace-history';
import { TraceForm } from './trace-form';
import { TraceLoad } from './trace-load';

/** Each kind's word, because state is never carried by colour alone. */
const KIND_WORDS: Record<TraceEventKind, string> = {
  HttpIn: '[http]',
  Log: '[log]',
  Span: '[span]',
  Outbox: '[outbox]',
  Publish: '[publish]',
  Consume: '[consume]',
  Saga: '[saga]',
  Queued: '[queued]',
  Error: '[error]',
};

/**
 * One correlation id's timeline (spec §5.9, §6; widget-workspace spec §5.2). Which id: the one in the route of the
 * built-in Trace page (`/trace/:correlationId`), which drives the load so the URL is shareable and the back button
 * works; else the one a link last pointed it at, if the widget follows; else the one it was typed or configured with.
 * Config: `correlationId` and `window` to start with, and `follow`, which makes a correlation-id link anywhere on the
 * page re-point this widget instead of opening the Trace page (`TraceFollow`). The id last traced is session state.
 */
@Component({
  selector: 'app-trace-widget',
  imports: [DatePipe, TraceForm],
  templateUrl: './trace-widget.html',
  styleUrl: './trace-widget.css',
  // Keep the whitespace between adjacent <td>s so row text reads as separate cells, as the Broker screen does.
  preserveWhitespaces: true,
})
export class TraceWidget extends TraceLoad {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute, { optional: true });

  protected override readonly addressed = !!this.route?.snapshot.paramMap.get('correlationId');

  /** A phone has no API screen to arrive from, and cannot open Explore, which is Grafana at the workstation's loopback. */
  readonly phone = inject(PHONE_VIEW);

  private readonly arrivedKeys = computed(() => new Set((this.diff()?.arrived ?? []).map(eventKey)));

  /** A timeline entry's link name, with where the entry came from. */
  exploreLabel = (source: string): string => $localize`Open this ${source}:source: entry in Grafana Explore`;

  /**
   * The id in the URL drives the load, and it is watched rather than read once: navigating from one
   * id to another reuses this component, so a constructor that only read the first param would leave
   * the old timeline on screen. In an effect, because the config, which names the window, arrives after the constructor.
   */
  constructor() {
    super();
    const params = this.route ? toSignal(this.route.paramMap) : undefined;
    effect(() => {
      const id = params?.()?.get('correlationId') ?? '';
      if (id !== '') untracked(() => this.trace(id));
    });
  }

  /**
   * Shows `id`: on the built-in Trace page by navigating to it, so the address says what is on screen (a link that
   * re-points a follower there does the same), anywhere else by loading it. Navigating to the address already showing
   * does nothing, so the id on screen is loaded directly.
   */
  protected override go(id: string): void {
    const onBuiltInPage = this.route?.snapshot.data['builtIn'] === 'trace';
    if (onBuiltInPage && this.route?.snapshot.paramMap.get('correlationId') !== id)
      void this.router.navigate(['/trace', id]);
    else this.trace(id);
  }

  kindWord(kind: TraceEventKind): string {
    return KIND_WORDS[kind];
  }

  /** Whether a row arrived since the previous fetch, so the table can say so in words as well as colour. */
  isArrived(event: TraceEvent): boolean {
    return this.arrivedKeys().has(eventKey(event));
  }
}
