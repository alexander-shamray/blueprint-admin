import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
// Static, not `await import` in a test: unbundled, Mermaid is over a thousand modules, which on a loaded machine take
// longer to load than a test's timeout. Loaded here, they load before any test's clock starts.
import mermaid from 'mermaid';
import { firstRender } from '../../../first-render-testing';
import { WIDGET_CONTEXT } from '../../widget-context';
import { WorkspaceService } from '../../workspace-service';
import { DIAGRAM_RENDERER } from './mermaid-diagram';
import { MERMAID_CONFIG, renderDiagram } from './mermaid-loader';
import { ARCHITECTURE_NOTE, BLANK_NOTE, TAB_ORDER_NOTE } from './note-presets';
import { NoteWidget } from './note-widget';
import { safeSvg } from './svg-safe';

const FENCE = '```';
const HOSTILE = [
  '# Title <img src=x onerror=alert(1)>',
  '',
  'Text <script>alert(2)</script> and <b onclick="alert(3)">bold</b>',
  '',
  '- item <a href="javascript:alert(4)">link</a>',
  '',
  `${FENCE}mermaid`,
  'flowchart LR',
  '  a["<script>alert(5)</script>"] --> b["<img src=x onerror=alert(6)>"]',
  FENCE,
].join('\n');

/** The source of the one mermaid fence a preset holds. */
function diagramOf(note: string): string {
  return note.split(`${FENCE}mermaid\n`)[1].split(`\n${FENCE}`)[0];
}

/** Every element under `root`, the open shadow roots it hosts included, where the diagram is drawn. */
function everyElement(root: Element): Element[] {
  return [...root.querySelectorAll('*')].flatMap((e) => [
    e,
    ...(e.shadowRoot ? everyElement(e.shadowRoot as unknown as Element) : []),
  ]);
}

describe('NoteWidget', async () => {
  let draw: ReturnType<typeof vi.fn<(source: string) => Promise<string>>>;

  function configure(): void {
    // What a Mermaid fault might return for the hostile fence: a drawing with script and handlers in it.
    draw = vi.fn(
      async () =>
        '<svg xmlns="http://www.w3.org/2000/svg"><script>alert(7)</script><g onclick="alert(8)"><text>ok</text></g></svg>',
    );
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: DIAGRAM_RENDERER, useValue: draw },
        { provide: WIDGET_CONTEXT, useValue: { instanceId: 'n1', pageId: 'p1' } },
      ],
    });
  }

  beforeEach(configure);

  async function render(source: string) {
    const fixture = TestBed.createComponent(NoteWidget);
    fixture.componentRef.setInput('config', { source });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  await firstRender(() => {
    configure();
    return render(HOSTILE);
  });

  it('never lets a script or an event handler in the source reach the DOM', async () => {
    const element: HTMLElement = (await render(HOSTILE)).nativeElement;

    const nodes = everyElement(element);
    expect(nodes.filter((n) => n.localName === 'script')).toEqual([]);
    for (const node of nodes) {
      expect([...node.attributes].map((a) => a.name).filter((n) => n.startsWith('on'))).toEqual([]);
      expect(node.getAttribute('href') ?? '').not.toMatch(/javascript:/i);
    }
    // The text stays, as text.
    expect(element.textContent).toContain('<script>alert(2)</script>');
    expect(element.querySelector('h3')?.textContent).toBe('Title <img src=x onerror=alert(1)>');
    // The drawing the stub returned kept its text and lost its script and handler.
    expect(nodes.find((n) => n.localName === 'text')?.textContent).toBe('ok');
  });

  it('draws a diagram, and the <style> it carries, inside a shadow root, so its rules style nothing else', async () => {
    draw.mockResolvedValue(
      '<svg xmlns="http://www.w3.org/2000/svg" id="m1"><style>#m1 text{fill:red} button{display:none}</style><text>ok</text></svg>',
    );
    const element: HTMLElement = (await render([`${FENCE}mermaid`, 'flowchart LR', FENCE].join('\n'))).nativeElement;

    const drawing = element.querySelector('app-mermaid-diagram .drawing') as HTMLElement;
    expect(drawing.hidden).toBe(false);
    expect(drawing.shadowRoot?.querySelector('svg style')?.textContent).toContain('button{display:none}');
    expect(element.querySelector('style, svg')).toBeNull();
  });

  it('draws a mermaid fence as a diagram and any other fence as code', async () => {
    const element: HTMLElement = (
      await render(['text', '', `${FENCE}mermaid`, 'flowchart LR', FENCE, '', `${FENCE}bash`, 'ls', FENCE].join('\n'))
    ).nativeElement;

    expect(draw).toHaveBeenCalledOnce();
    expect(draw).toHaveBeenCalledWith('flowchart LR');
    expect(element.querySelectorAll('app-mermaid-diagram').length).toBe(1);
    expect(element.querySelector('pre.code')?.textContent).toBe('ls');
  });

  it('shows the source and Mermaid’s message when a diagram cannot be drawn', async () => {
    draw.mockRejectedValue(new Error('Parse error on line 2'));
    const element: HTMLElement = (await render([`${FENCE}mermaid`, 'not a diagram', FENCE].join('\n'))).nativeElement;

    expect(element.querySelector('[role=alert]')?.textContent).toContain('Parse error on line 2');
    expect(element.querySelector('pre.source')?.textContent).toBe('not a diagram');
  });

  it('says so when empty, and is a textarea while the layout is being edited, saving what is typed', async () => {
    const fixture = await render('');
    expect(fixture.nativeElement.textContent).toContain('This note is empty');

    const workspace = TestBed.inject(WorkspaceService);
    const configure = vi.spyOn(workspace, 'configureWidget').mockImplementation(() => undefined);
    workspace.editing.set(true);
    fixture.detectChanges();
    const area = fixture.nativeElement.querySelector('textarea') as HTMLTextAreaElement;
    area.value = '# Hello';
    area.dispatchEvent(new Event('input'));
    expect(configure).toHaveBeenCalledWith('p1', 'n1', { source: '# Hello' });
  });

  it('refuses a diagram the styling and security keys, so its own directive changes nothing (#618)', async () => {
    mermaid.initialize(MERMAID_CONFIG);
    const steer = {
      theme: 'forest',
      themeVariables: { primaryColor: '#ff0000' },
      fontFamily: 'Wingdings',
      themeCSS: '} body{visibility:hidden} g{',
      htmlLabels: true,
      flowchart: { htmlLabels: true },
      imageLabels: true,
      securityLevel: 'loose',
      secure: [],
    };
    const source = 'flowchart LR\n  a["one <img src=\'https://example.com/x.png\'>"] --> b';

    const plain = await mermaid.render('same', source);
    const steered = await mermaid.render('same', `%%{init:${JSON.stringify(steer)}}%%\n${source}`);

    expect(plain.svg).toContain('--_mb');
    expect(steered.svg).toBe(plain.svg);
  });

  // The real Mermaid, which needs no layout engine: what a release starts drawing with and `safeSvg` does not know would
  // otherwise go missing from a drawing without a word.
  it.each([
    ['the architecture preset', diagramOf(ARCHITECTURE_NOTE), 'Admin.Host'],
    ['the tab order preset', diagramOf(TAB_ORDER_NOTE), 'Transcript'],
    ['the blank preset', diagramOf(BLANK_NOTE), 'a'],
    [
      'a request sequence',
      'sequenceDiagram\nautonumber\nparticipant C as Caller\nparticipant S0 as Gateway.Api\nC->>S0: GET /x\n' +
        'S0->>S0: work\nrect rgb(255, 224, 224)\nNote over S0: failed: boom\nend',
      'failed: boom',
    ],
  ])('draws %s, and the sanitiser takes nothing from it', async (_, source, words) => {
    const svg = await renderDiagram(source);
    const drawn = document.importNode(new DOMParser().parseFromString(svg, 'image/svg+xml').documentElement, true);
    const safe = safeSvg(svg)!;

    expect(safe.textContent).toContain(words);
    expect(safe.outerHTML).toBe(drawn.outerHTML);
  });

  it('keeps the words of a label Mermaid drew as a link', async () => {
    const svg = safeSvg(await renderDiagram('flowchart LR\n  a["read <a href=\'https://example.com\'>the docs</a>"]'))!;

    expect(svg.textContent).toContain('the docs');
    expect(svg.querySelector('a')).toBeNull();
  });
});
