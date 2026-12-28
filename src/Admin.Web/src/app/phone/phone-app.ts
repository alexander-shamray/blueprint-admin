import { DatePipe } from '@angular/common';
import { Component, ViewEncapsulation, inject, signal } from '@angular/core';
import { QueuesWidget } from '../features/broker/widgets/queues-widget';
import { MapWidget } from '../features/map/widgets/map-widget';
import { StackFeed } from '../features/stack/stack-feed';
import { AlertsWidget } from '../features/stack/widgets/alerts-widget';
import { ComposeServicesWidget } from '../features/stack/widgets/compose-services-widget';
import { GoldenSignalsWidget } from '../features/stack/widgets/golden-signals-widget';
import { OutboxWidget } from '../features/stack/widgets/outbox-widget';
import { ReachabilityWidget } from '../features/stack/widgets/reachability-widget';
import { TraceWidget } from '../features/trace/widgets/trace-widget';
import { PhoneConnection } from './phone-connection';
import { PhoneJobs } from './phone-jobs';

/**
 * The console at the phone's address (spec §8): the desktop's read-only widgets in one set order. It reads and writes no
 * workspace, so nothing here reaches the layout the desktop saves.
 */
@Component({
  selector: 'app-root',
  imports: [
    AlertsWidget,
    ComposeServicesWidget,
    DatePipe,
    GoldenSignalsWidget,
    MapWidget,
    OutboxWidget,
    PhoneJobs,
    QueuesWidget,
    ReachabilityWidget,
    TraceWidget,
  ],
  templateUrl: './phone-app.html',
  styleUrl: './phone-app.css',
  // The sheet sizes the widgets' own buttons and fields for a finger; every rule of it is under .phone.
  encapsulation: ViewEncapsulation.None,
})
export class PhoneApp {
  /** Reachability keeps its last answer without a word, and a workstation asleep is what a phone meets most. */
  readonly stack = inject(StackFeed).stack;
  readonly down = inject(PhoneConnection).down;
  /** The queues are what an operator watches for, so they are read again by themselves; the page being hidden stops it. */
  readonly watched = { autoRefresh: true };
  /** The map reads the broker when it appears, so it appears when it is opened. */
  readonly mapOpen = signal(false);
}
