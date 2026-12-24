import { Component, ElementRef, InjectionToken, effect, inject, input, signal, viewChild } from '@angular/core';
import { renderDiagram } from './mermaid-loader';
import { safeSvg } from './svg-safe';

/** Draws a diagram's source as SVG text; a token so a widget's test can draw without Mermaid. */
export const DIAGRAM_RENDERER = new InjectionToken<(source: string) => Promise<string>>('DIAGRAM_RENDERER', {
  providedIn: 'root',
  factory: () => renderDiagram,
});

/**
 * One Mermaid diagram (widget-workspace spec §8.3). The drawing passes through `safeSvg` before it joins the page, and
 * a source Mermaid refuses is shown as text beside Mermaid's message, so nothing the operator wrote is hidden.
 */
@Component({
  selector: 'app-mermaid-diagram',
  template: `
    @if (error(); as message) {
      <p class="error" role="alert" i18n>The diagram could not be drawn: {{ message }}</p>
      <pre class="source" tabindex="0">{{ source() }}</pre>
    }
    <div class="drawing" #drawing [hidden]="!drawn()"></div>
  `,
  styles: `
    :host {
      display: block;
    }
    /* Mermaid's neutral theme is drawn for a light page, whatever the console's theme. */
    .drawing {
      background: #fff;
      color: #000;
      border-radius: 0.25rem;
      padding: 0.5rem;
      overflow: auto;
      /* A shadow root scopes selectors, not layout: this keeps a fixed or absolute shape inside the drawing. */
      contain: paint;
    }
    .error {
      color: var(--mat-sys-error);
      margin: 0 0 0.5rem;
      /* Mermaid's message quotes the line it stopped at, with a caret under the place. */
      white-space: pre-wrap;
      font-family: monospace;
    }
    .source {
      margin: 0;
      overflow: auto;
    }
  `,
})
export class MermaidDiagram {
  private readonly draw = inject(DIAGRAM_RENDERER);
  private readonly drawing = viewChild.required<ElementRef<HTMLElement>>('drawing');

  readonly source = input.required<string>();
  protected readonly error = signal<string | null>(null);
  protected readonly drawn = signal(false);

  /** Bumped by each draw, so a slow one that is overtaken by a newer source does not put its drawing back. */
  private latest = 0;

  constructor() {
    effect(() => {
      const source = this.source();
      const target = this.shadow();
      const mine = ++this.latest;
      this.draw(source).then(
        (svg) => {
          if (mine !== this.latest) return;
          const drawn = safeSvg(svg);
          target.replaceChildren(...(drawn ? [frame(), drawn] : []));
          this.drawn.set(drawn !== null);
          this.error.set(drawn ? null : $localize`Mermaid did not return a drawing.`);
        },
        (e: unknown) => {
          if (mine !== this.latest) return;
          target.replaceChildren();
          this.drawn.set(false);
          this.error.set(e instanceof Error ? e.message : String(e));
        },
      );
    });
  }

  // A <style> in the drawing would otherwise reach the whole console (§8.3). Mermaid writes one for few diagrams, and
  // `safeSvg` keeps it, so the drawing goes into a shadow root, where its rules style the drawing alone.
  private shadow(): ShadowRoot {
    const host = this.drawing().nativeElement;
    return host.shadowRoot ?? host.attachShadow({ mode: 'open' });
  }
}

function frame(): HTMLStyleElement {
  const style = document.createElement('style');
  style.textContent = 'svg { max-width: 100%; height: auto; }';
  return style;
}
