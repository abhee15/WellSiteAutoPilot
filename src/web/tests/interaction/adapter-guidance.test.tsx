import { describe, expect, it } from 'vitest';
import { classGuidanceFrom, implausibleForClass, namedReadingMatcher } from '../../src/views/adapterGuidance';

const op = (quantity: string, extra: Record<string, unknown> = {}) => ({
  key: quantity + String(Math.random()),
  capabilityId: 'engineering.current',
  quantity,
  resourceKind: 'acme.unit',
  ...extra,
});
const adapter = (
  operations: unknown[],
  classification: unknown = {
    attributeKey: 'kind',
    label: 'Kind',
    classes: [
      { key: 'a', displayName: 'A' },
      { key: 'b', displayName: 'B' },
      { key: 'c', displayName: '' },
    ],
  },
) => ({
  adapterKey: 'acme',
  assetTypes: [{ resourceKind: 'acme.unit', singular: 'unit', plural: 'units', classification }],
  operations,
});

describe('class guidance read from an adapter description', () => {
  it('adds up the classes of two reads of one reading, and lets a read for every class win', () => {
    const [type] = classGuidanceFrom([
      adapter([
        op('X', { appliesTo: ['a'] }),
        op('X', { appliesTo: ['b'] }),
        op('Y', { appliesTo: ['a'] }),
        op('Y'),
        op('Z', { appliesTo: ['a'] }),
        op('Z', { appliesTo: null }),
      ]),
    ] as never);
    expect(type?.classes.map((item) => item.displayName)).toEqual(['A', 'B', 'c']);
    expect(implausibleForClass(type!, 'b', 'engineering.current', 'X')).toBe(false);
    expect(implausibleForClass(type!, 'c', 'engineering.current', 'X')).toBe(true);
    expect(implausibleForClass(type!, 'b', 'engineering.current', 'Y')).toBe(false);
    expect(implausibleForClass(type!, 'b', 'engineering.current', 'Z')).toBe(false);
    expect(implausibleForClass(type!, '', 'engineering.current', 'X')).toBe(false);
    // A reading the asset type does not describe, or one on another capability, is never second-guessed.
    expect(implausibleForClass(type!, 'c', 'engineering.current', 'Unknown')).toBe(false);
    expect(implausibleForClass(type!, 'c', 'engineering.daily', 'X')).toBe(false);
  });

  it('skips unclassified asset types, reads of other asset types and families', () => {
    expect(classGuidanceFrom([adapter([op('X')], null)] as never)).toEqual([]);
    expect(classGuidanceFrom([{ adapterKey: 'old', operations: [] }] as never)).toEqual([]);
    const [type] = classGuidanceFrom([
      adapter([
        op('X', { resourceKind: 'acme.other', appliesTo: ['a'] }),
        op('F', { quantityPattern: 'F[0-9]', appliesTo: ['a'] }),
      ]),
    ] as never);
    expect(type?.appliesTo.size).toBe(0);
  });
});

describe('named readings', () => {
  it('matches any of the adapter’s patterns on the capability, as a whole name', () => {
    const match = namedReadingMatcher(
      [
        adapter([
          op('P1', { quantityPattern: 'P[0-9]' }),
          op('Q1', { quantityPattern: 'Q[0-9]' }),
          op('D', { capabilityId: 'engineering.daily', quantityPattern: 'D.*' }),
        ]),
      ] as never,
      'engineering.current',
    )!;
    expect(match('P1')).toBe(true);
    expect(match('Q2')).toBe(true);
    expect(match('P12')).toBe(false);
    expect(match('D1')).toBe(false);
    expect(match('')).toBe(false);
    expect(namedReadingMatcher([adapter([op('X')])] as never, 'engineering.current')).toBeNull();
  });
});
