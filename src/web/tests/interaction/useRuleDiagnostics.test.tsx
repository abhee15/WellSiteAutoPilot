import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DIAGNOSTICS_DELAY_MS, useRuleDiagnostics } from '../../src/views/useRuleDiagnostics';

const answer = {
  diagnostics: [{ code: 'X', severity: 'error', message: 'm', path: 'rules[0].when', start: 1, end: 2 }],
  catalogue: { inputs: [], parameters: [], calculations: [], functions: [], operators: [] },
};

describe('useRuleDiagnostics', () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.useFakeTimers();
    fetchMock.mockReset();
    fetchMock.mockImplementation(() => Promise.resolve(new Response(JSON.stringify(answer), { status: 200 })));
    vi.stubGlobal('fetch', fetchMock);
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('debounces typing into one request and tags the answer with its text', async () => {
    const { result, rerender } = renderHook(({ json }) => useRuleDiagnostics('d1', json, []), {
      initialProps: { json: '{"a":1}' },
    });
    rerender({ json: '{"a":2}' });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(DIAGNOSTICS_DELAY_MS + 1);
    });
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls[0]![0]).toBe('/api/v1/guided-module-drafts/d1/rules-diagnostics');
    expect(result.current.result?.forJson).toBe('{"a":2}');
    expect(result.current.result?.diagnostics[0]?.path).toBe('rules[0].when');
  });

  it('aborts the request that is still in flight when the text changes', async () => {
    fetchMock.mockImplementation(() => new Promise(() => undefined));
    const { rerender } = renderHook(({ json }) => useRuleDiagnostics('d1', json, []), { initialProps: { json: 'a' } });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(DIAGNOSTICS_DELAY_MS + 1);
    });
    const signal = (fetchMock.mock.calls[0]![1] as RequestInit).signal!;
    rerender({ json: 'b' });
    expect(signal.aborted).toBe(true);
  });

  it('asks nothing before the draft is saved', async () => {
    renderHook(() => useRuleDiagnostics(undefined, '{}', []));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(DIAGNOSTICS_DELAY_MS * 2);
    });
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
