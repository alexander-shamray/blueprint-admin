import { leaveWheelToPage } from './graph-loader';

describe('leaveWheelToPage', () => {
  function drawing() {
    const container = document.createElement('div');
    const canvas = container.appendChild(document.createElement('canvas'));
    const release = leaveWheelToPage(container);
    const zoom = vi.fn();
    // As Cytoscape listens: on the container, capturing, set after the drawing's own.
    container.addEventListener('wheel', zoom, true);
    const wheel = (ctrlKey: boolean): boolean =>
      canvas.dispatchEvent(new WheelEvent('wheel', { bubbles: true, cancelable: true, ctrlKey }));
    return { zoom, wheel, release };
  }

  it('keeps a plain wheel from the drawing and lets the page scroll', () => {
    const { zoom, wheel } = drawing();

    expect(wheel(false)).toBe(true);
    expect(zoom).not.toHaveBeenCalled();
  });

  it('hands the drawing a wheel with Ctrl, as a pinch arrives, and every wheel once it is released', () => {
    const { zoom, wheel, release } = drawing();

    wheel(true);
    expect(zoom).toHaveBeenCalledTimes(1);

    release();
    wheel(false);
    expect(zoom).toHaveBeenCalledTimes(2);
  });
});
