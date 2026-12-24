import type { MermaidConfig } from 'mermaid';

/**
 * Mermaid's settings (widget-workspace spec §8.3): the strict security level, which refuses click handlers and any link
 * that would run script. A label is only ever SVG text, since the plugin that draws HTML in one is not registered.
 *
 * `secure` names the keys a diagram's own `%%{init}%%` directive or front matter may not set, so every diagram is drawn
 * in this one theme (#618); a diagram may still style its own shapes, or the fonts of its own section. The security keys
 * need no entry: Mermaid refuses a diagram those whatever this list says, and has no `themeCSS`, `htmlLabels` or
 * `dompurifyConfig` left to set.
 */
export const MERMAID_CONFIG: MermaidConfig = {
  startOnLoad: false,
  securityLevel: 'strict',
  secure: ['theme', 'themeVariables', 'fontFamily'],
  theme: 'neutral',
};

let loaded: Promise<typeof import('mermaid').default> | undefined;
let counter = 0;

/** Mermaid, fetched on the first diagram and initialised once; the sequence diagram (§8.2) shares it. */
function mermaid(): Promise<typeof import('mermaid').default> {
  loaded ??= import('mermaid').then((m) => {
    m.default.initialize(MERMAID_CONFIG);
    return m.default;
  });
  // A chunk that failed to load is tried again by the next diagram, not remembered as failed until a reload.
  loaded.catch(() => (loaded = undefined));
  return loaded;
}

/** The SVG text of a diagram's source. Rejects with Mermaid's own message when the source is not a diagram. */
export async function renderDiagram(source: string): Promise<string> {
  return (await (await mermaid()).render(`note-diagram-${++counter}`, source)).svg;
}
