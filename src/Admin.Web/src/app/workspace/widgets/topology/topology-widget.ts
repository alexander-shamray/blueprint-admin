import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { BrokerFeed } from '../../../features/broker/broker-feed';
import { MapFeed } from '../../../features/map/map-feed';
import { StackFeed } from '../../../features/stack/stack-feed';
import { widgetsOf } from '../../built-in-pages';
import { pollWhenOn } from '../../polled-feed';
import { injectWidgetContext } from '../../widget-context';
import { WorkspaceService } from '../../workspace-service';
import { WidgetSessionStore } from '../../widget-session-store';
import { GRAPH_FACTORY, GraphView } from './graph-loader';
import { Position, TopologyNode, positionsOf, topologyOf } from './topology-graph';

/** What one press of Zoom in multiplies the drawing's zoom by. */
const ZOOM_STEP = 1.25;

/**
 * The platform as it is now (widget-workspace spec §8.1): the gateway, the services, their queues and the exchanges the
 * queues are bound from, drawn with Cytoscape and the dagre layout, coloured by what the stack and the broker say, and
 * read again on the Map's 5 s while the widget shows. Nothing is drawn by hand: the host's map and the stack are the
 * data, and a place where the map and the tables disagree is listed under the drawing, never drawn as resolved. The same
 * nodes are listed in words under it, which is also how a keyboard reaches one.
 *
 * Config: `autoRefresh`, on until switched off, and `positions`, where the operator dragged a node to; Re-layout
 * empties it. Session state: none.
 */
@Component({
  selector: 'app-topology-widget',
  templateUrl: './topology-widget.html',
  styleUrl: './topology-widget.css',
  preserveWhitespaces: true,
})
export class TopologyWidget {
  readonly feed = inject(MapFeed);
  private readonly stack = inject(StackFeed);
  private readonly broker = inject(BrokerFeed);
  private readonly workspace = inject(WorkspaceService);
  private readonly sessions = inject(WidgetSessionStore);
  private readonly router = inject(Router);
  private readonly context = injectWidgetContext();
  private readonly createGraph = inject(GRAPH_FACTORY);

  readonly config = input<Record<string, unknown>>({});
  private readonly canvas = viewChild.required<ElementRef<HTMLElement>>('canvas');

  readonly autoRefresh = computed(() => this.config()['autoRefresh'] !== false);
  private readonly positions = computed(() => positionsOf(this.config()['positions']));

  /** The graph the map and the stack make; null until the map has answered. */
  readonly topology = computed(() => {
    const map = this.feed.map.value();
    if (!map) return null;
    const rates = this.feed.rates();
    return topologyOf(map, {
      stack: this.stack.stack.value(),
      rate: (q) => rates.get(q),
      rateText: (q) => this.feed.rateOf(q),
    });
  });

  /** The nodes the operator can click, each with the state in words. */
  readonly listed = computed(() => (this.topology()?.nodes ?? []).filter((n) => n.kind !== 'exchange'));

  readonly summary = computed(() => {
    const nodes = this.topology()?.nodes ?? [];
    const count = (kind: TopologyNode['kind']): number => nodes.filter((n) => n.kind === kind).length;
    return $localize`Platform diagram, services: ${count('service') + count('gateway')}:services:, queues: ${count('queue')}:queues:. The same nodes are listed under it.`;
  });

  /** The library could not be fetched or the drawing failed. */
  readonly drawError = signal<string | null>(null);
  /** What the last click did, when it was not obvious from where it went. */
  readonly notice = signal<string | null>(null);

  private view: GraphView | null = null;
  private readonly drawn = signal<GraphView | null>(null);

  constructor() {
    this.feed.show(inject(DestroyRef));
    pollWhenOn(this.feed.map, this.autoRefresh);
    // The stack is read with each map answer, so the colours and the depths come from the same moment and the 5 s is the
    // Map's alone; the Stack's own 3 s tick runs only while a Stack widget is showing.
    effect(() => {
      this.feed.map.value();
      untracked(() => this.stack.stack.refresh());
    });

    effect((onCleanup) => {
      const container = this.canvas().nativeElement;
      let gone = false;
      let made: GraphView | undefined;
      this.createGraph(container, { tap: (id) => this.activate(id), moved: (id, at) => this.moved(id, at) }).then(
        (view) => {
          if (gone) {
            view.destroy();
            return;
          }
          made = view;
          this.view = view;
          this.drawn.set(view);
        },
        (e: unknown) => {
          if (!gone) this.drawError.set(e instanceof Error ? e.message : String(e));
        },
      );
      onCleanup(() => {
        gone = true;
        made?.destroy();
        this.view = null;
        untracked(() => this.drawn.set(null));
      });
    });

    effect(() => {
      const view = this.drawn();
      const topology = this.topology();
      const positions = this.positions();
      if (view && topology) view.show(topology, positions);
    });
  }

  /** A node was clicked, in the drawing or in the list. */
  activate(id: string): void {
    const node = this.topology()?.nodes.find((n) => n.id === id);
    if (!node) return;
    this.notice.set(null);
    if (node.kind === 'queue') this.openQueue(node);
    else if (node.kind === 'service' || node.kind === 'gateway') this.openService(node);
  }

  /** A service points a Logs widget on this page at its Compose service, or opens the Logs page. */
  private openService(node: TopologyNode): void {
    if (node.compose === null) {
      this.notice.set($localize`${node.name}:name: has no Compose service to follow.`);
      return;
    }
    const pointed = this.point('logs', 'logs', [node.compose]);
    if (pointed === 'here')
      this.notice.set($localize`The Logs widget on this page now shows ${node.compose}:service:.`);
    else if (pointed === null) void this.router.navigateByUrl('/logs');
  }

  /**
   * A parked queue opens in the dead-letter workbench; any other points a Queues widget at it, or opens the Broker page.
   * A workbench this page holds but is not showing, as while this diagram is maximised, is said rather than left for
   * the Broker page, which would drop the page's state.
   */
  private openQueue(node: TopologyNode): void {
    if (node.parkedQueue !== null && this.broker.workbenches() > 0) {
      this.broker.requestOpen(node.parkedQueue);
      this.notice.set($localize`The dead-letter workbench on this page opened ${node.parkedQueue}:queue:.`);
    } else if (node.parkedQueue !== null && this.onPage('dead-letters')) {
      this.notice.set(
        $localize`The dead-letter workbench on this page is not showing; restore the page's layout to open ${node.parkedQueue}:queue: in it.`,
      );
    } else {
      const pointed = node.parkedQueue === null ? this.point('queues', 'broker', node.name) : null;
      if (pointed === 'here') this.notice.set($localize`The Queues widget on this page shows ${node.name}:queue:.`);
      else if (pointed === null) void this.router.navigateByUrl('/broker');
    }
  }

  /** Whether the page being shown holds a widget of `type`, whether or not it is showing. */
  private onPage(type: string): boolean {
    const current = this.workspace.currentPage();
    return current ? widgetsOf(current).some((w) => w.type === type) : false;
  }

  /**
   * Points the first widget of `type` on the page being shown at `value`, which that widget keeps as session state and
   * shows over its configured view until the operator takes it off (§4.2): the saved page is not touched. A page with
   * no such widget sends the click to the `screen` built-in page and points the widget there, so it opens filtered
   * rather than showing everything. `'here'` and `'there'` say which; null when neither page has the widget.
   */
  private point(type: string, screen: string, value: string | string[]): 'here' | 'there' | null {
    const current = this.workspace.currentPage();
    const here = current ? widgetsOf(current).find((w) => w.type === type) : undefined;
    if (here) {
      this.sessions.state<string | string[] | null>(here.id, 'pointed', null).set(value);
      return 'here';
    }
    const page = this.workspace.pages().find((p) => p.builtIn === screen);
    const there = page ? widgetsOf(page).find((w) => w.type === type) : undefined;
    if (!page || !there) return null;
    this.sessions.state<string | string[] | null>(there.id, 'pointed', null).set(value);
    void this.router.navigate(this.workspace.pageLink(page.id));
    return 'there';
  }

  /** A node was dropped: kept in this widget's config, so the arrangement outlives the tab. */
  private moved(id: string, at: Position): void {
    if (this.context) {
      this.workspace.configureWidget(this.context.pageId, this.context.instanceId, {
        ...this.config(),
        positions: { ...this.positions(), [id]: at },
      });
    }
  }

  zoomIn(): void {
    this.view?.zoom(ZOOM_STEP);
  }

  zoomOut(): void {
    this.view?.zoom(1 / ZOOM_STEP);
  }

  fit(): void {
    this.view?.fit();
  }

  /** Forgets where the operator put things and lays everything out again. */
  relayout(): void {
    if (this.context)
      this.workspace.configureWidget(this.context.pageId, this.context.instanceId, { ...this.config(), positions: {} });
    this.view?.relayout();
  }
}
