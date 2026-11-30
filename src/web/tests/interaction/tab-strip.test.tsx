import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { TabStrip } from '../../src/components/TabStrip';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

function size(visible: number, content: number) {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(visible);
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(content);
}

it('marks the edges where more tabs are scrolled out of sight', () => {
  size(300, 500);
  render(
    <TabStrip label="Pages" mode="navigation">
      <a href="#a">First</a>
    </TabStrip>,
  );
  const strip = screen.getByRole('navigation', { name: 'Pages' });
  expect(strip.hasAttribute('data-more-start')).toBe(false);
  expect(strip.hasAttribute('data-more-end')).toBe(true);
  strip.scrollLeft = 100;
  fireEvent.scroll(strip);
  expect(strip.hasAttribute('data-more-start')).toBe(true);
  expect(strip.hasAttribute('data-more-end')).toBe(true);
  strip.scrollLeft = 200;
  fireEvent.scroll(strip);
  expect(strip.hasAttribute('data-more-end')).toBe(false);
});

it('adds no cue when every tab fits', () => {
  size(500, 500);
  render(
    <TabStrip label="Details" mode="tabs">
      <button type="button" role="tab">
        Only
      </button>
    </TabStrip>,
  );
  const strip = screen.getByRole('tablist', { name: 'Details' });
  expect(strip.hasAttribute('data-more-start')).toBe(false);
  expect(strip.hasAttribute('data-more-end')).toBe(false);
});
