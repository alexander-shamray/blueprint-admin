import { safeSvg } from './svg-safe';

const wrap = (inner: string, attributes = '') =>
  `<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" ${attributes}>${inner}</svg>`;

describe('safeSvg', () => {
  it('keeps a drawing as it was', () => {
    const svg = safeSvg(wrap('<g><rect width="10" height="5"/><text>label</text></g><marker id="m"/>'))!;
    expect(svg.querySelectorAll('rect, text, marker').length).toBe(3);
    expect(svg.textContent).toBe('label');
  });

  it('drops a script, an event handler and a foreignObject, wherever they sit', () => {
    const svg = safeSvg(
      wrap(
        '<script>alert(1)</script><g onclick="alert(2)"><rect onmouseover="alert(3)"/></g>' +
          '<foreignObject><div xmlns="http://www.w3.org/1999/xhtml" onclick="alert(4)">x</div></foreignObject>',
        'onload="alert(5)"',
      ),
    )!;
    const html = svg.outerHTML;
    expect(html).not.toMatch(/script|onclick|onmouseover|onload|foreignObject|alert/i);
    expect(svg.querySelector('rect')).not.toBeNull();
  });

  it('drops an animation, a use and an element it does not know, with what they hold', () => {
    const svg = safeSvg(
      wrap(
        '<use href="#a"/><animate attributeName="href" to="javascript:alert(2)"/><set attributeName="onclick" to="alert(3)"/>' +
          '<image href="https://example.com/x.png"/><madeup><text>z</text></madeup><rect id="kept"/>',
      ),
    )!;
    expect(svg.outerHTML).not.toMatch(/javascript|example\.com|use|animate|set|image|madeup|>z</);
    expect(svg.querySelector('#kept')).not.toBeNull();
  });

  it('takes a link off and keeps what it held, judged like the rest of the drawing', () => {
    const svg = safeSvg(
      wrap(
        '<a href="javascript:alert(1)"><g onclick="alert(2)"><text>x</text></g><script>alert(3)</script></a>' +
          '<text>see <a xlink:href="https://example.com"><tspan>the <a href="https://example.com/b">docs</a></tspan></a></text>',
      ),
    )!;
    expect(svg.outerHTML).not.toMatch(/<a|href|javascript|example\.com|onclick|script|alert/);
    expect([...svg.querySelectorAll('text')].map((t) => t.textContent)).toEqual(['x', 'see the docs']);
  });

  it('judges a name by its namespace, so a prefix cannot disguise an element or an attribute', () => {
    const svg = safeSvg(
      '<svg xmlns="http://www.w3.org/2000/svg" xmlns:x="http://www.w3.org/1999/xlink" xmlns:h="http://www.w3.org/1999/xhtml">' +
        '<h:script>alert(1)</h:script><h:div onclick="alert(2)">no</h:div>' +
        '<marker x:href="https://example.com" h:onclick="alert(3)" id="m"/></svg>',
    )!;
    expect(svg.outerHTML).not.toMatch(/script|div|onclick|example\.com|alert/);
    expect(svg.querySelector('marker')).not.toBeNull();
  });

  it('keeps a reference to an id inside the drawing and drops css that reaches outside it', () => {
    const svg = safeSvg(
      wrap(
        '<style>.a{fill:url(#g)} .b{background:url(https://example.com/x)} @import "https://example.com/y.css";</style>' +
          '<rect id="r" style="fill:url(#g)"/><rect id="s" style="fill:url(https://example.com/z)"/><marker href="#m"/>',
      ),
    )!;
    expect(svg.querySelector('style')?.textContent).toBe('');
    expect(svg.querySelector('#r')?.getAttribute('style')).toBe('fill:url(#g)');
    expect(svg.querySelector('#s')?.hasAttribute('style')).toBe(false);
    expect(svg.querySelector('marker')?.getAttribute('href')).toBe('#m');
  });

  it('drops a reference that leaves the drawing from any attribute, and from CSS written with escapes', () => {
    const svg = safeSvg(
      wrap(
        '<rect id="a" fill="url(https://example.com/x)"/><rect id="b" filter="url(#f)"/>' +
          '<rect id="c" style="fill:u\\72l(https://example.com/y)"/><rect id="d" style="background:image-set(\'https://example.com/z\' 1x)"/>' +
          '<style>.a{fill:\\75rl(https://example.com/w)}</style>',
      ),
    )!;
    expect(svg.outerHTML).not.toMatch(/example\.com/);
    expect(svg.querySelector('#a')?.hasAttribute('fill')).toBe(false);
    expect(svg.querySelector('#b')?.getAttribute('filter')).toBe('url(#f)');
  });

  it('drops a style that reaches past the shadow root the drawing is drawn under, however it is spelt', () => {
    for (const rule of [
      ':host{position:fixed;inset:0}',
      ':HOST(.drawing){display:none}',
      '\\3a host{z-index:9}',
      ':/**/host{display:none}',
      '@font-face{font-family:Roboto;src:local(Comic Sans MS)}',
      '@property --mat-sys-error{syntax:"*";inherits:false}',
      '#m1 a{font-family:"/*"} :host{position:fixed;inset:0} #m1 b{font-family:"*/"}',
    ]) {
      const svg = safeSvg(wrap(`<style>#m1 text{fill:red} ${rule}</style><text>ok</text>`))!;
      expect(svg.querySelector('style')?.textContent).toBe('');
    }
    expect(safeSvg(wrap('<style>#m1 text{fill:red}</style>'))!.querySelector('style')?.textContent).toBe(
      '#m1 text{fill:red}',
    );
  });

  it('judges a style by the text a browser applies, so an element inside it cannot split a word', () => {
    for (const rule of [
      ':ho<g>x</g>st{position:fixed}',
      '.a{fill:ur<title>x</title>l(https://example.com/x)}',
      '@imp<desc/>ort "https://example.com/y.css";',
      '@font-<g><title>x</title></g>face{font-family:x}',
      ':ho<!-- x -->st{position:fixed}',
      ':ho<![CDATA[st{position:fixed}]]>',
      ':ho<a/>st{position:fixed}',
    ]) {
      const style = safeSvg(wrap(`<style>#m1 text{fill:red} ${rule}</style>`))!.querySelector('style')!;
      expect(style.textContent, rule).toBe('');
    }

    const kept = safeSvg(wrap('<style>#m1 text{<title>x</title>fill:red}</style>'))!.querySelector('style')!;
    expect(kept.children).toHaveLength(0);
    expect(kept.textContent).toBe('#m1 text{fill:red}');
  });

  it('answers null for text that is not one SVG document', () => {
    expect(safeSvg('<div>no</div>')).toBeNull();
    expect(safeSvg('<svg')).toBeNull();
    expect(safeSvg('<html xmlns="http://www.w3.org/1999/xhtml"><body/></html>')).toBeNull();
  });
});
