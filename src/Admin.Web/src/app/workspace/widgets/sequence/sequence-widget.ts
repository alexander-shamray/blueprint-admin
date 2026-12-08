import { DatePipe } from '@angular/common';
import { Component, computed } from '@angular/core';
import { TraceForm } from '../../../features/trace/widgets/trace-form';
import { TraceLoad } from '../../../features/trace/widgets/trace-load';
import { MermaidDiagram } from '../note/mermaid-diagram';
import { sequenceOf } from './sequence-source';

/**
 * Where one request went and which hop was slow (widget-workspace spec §8.2): a Mermaid sequence diagram of the Trace
 * timeline, read through the same endpoint and kept in the same `TraceHistory`, so no host read is new. Config:
 * `correlationId` and `window` to start with, and `follow`, which re-points it at the last Trace link. It is drawn when
 * asked (Draw, Reload, a configured or linked id) and never polled. The id last drawn and the window chosen are session
 * state (§4.2). Each arrow is numbered, and the numbered list under the diagram links its span in Grafana Explore.
 */
@Component({
  selector: 'app-sequence-widget',
  imports: [DatePipe, MermaidDiagram, TraceForm],
  templateUrl: './sequence-widget.html',
  styleUrl: './sequence-widget.css',
})
export class SequenceWidget extends TraceLoad {
  /** An arrow's link name, with its place in the list. */
  arrowLabel = (n: number): string => $localize`Open arrow ${n}:n: in Grafana Explore`;

  /** The diagram of the timeline on screen; null while there is none, or when it holds nothing to draw. */
  readonly sequence = computed(() => {
    const view = this.view();
    return view ? sequenceOf(view) : null;
  });
}
