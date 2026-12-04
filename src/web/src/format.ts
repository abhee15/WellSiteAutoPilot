export function formatTimestamp(value?: string | null) {
  if (!value) {
    return '—';
  }

  const timestamp = new Date(value);
  return Number.isNaN(timestamp.getTime()) ? value : timestamp.toLocaleString(undefined, { timeZoneName: 'short' });
}

export function shortId(value?: string | null) {
  if (!value) {
    return '—';
  }

  return value.length > 12 ? `${value.slice(0, 8)}…` : value;
}

export function toCssToken(value?: string | null) {
  return (value ?? 'unknown').toLowerCase().replace(/[^a-z0-9]+/g, '-');
}

/** A clock time with its zone, for "Updated" lines. */
export function formatClock(value: Date): string {
  return value.toLocaleTimeString(undefined, { timeZoneName: 'short' });
}

/** A span of seconds in the largest sensible unit, such as "15 minutes" or "3.0 years". */
export function formatAge(seconds: number): string {
  const units: [string, number][] = [
    ['year', 365 * 86400],
    ['day', 86400],
    ['hour', 3600],
    ['minute', 60],
  ];
  for (const [name, size] of units) {
    if (seconds >= size) {
      const count = seconds / size;
      const text = (count < 10 ? count.toFixed(1) : String(Math.round(count))).replace(/\.0$/, '');
      return `${text} ${name}${text === '1' ? '' : 's'}`;
    }
  }
  return `${Math.round(seconds)} seconds`;
}
