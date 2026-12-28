import { createContext, useContext, useState } from 'react';
import type { ReactNode } from 'react';
import { TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { ruleLimits } from './rulesContract.generated';
import type { NameProblem, RulesModel } from './rulesModel';
import { renameEverywhere, usesOf } from './rulesReferences';
import type { NamedContent, NamedItemKind, RenameKind, UsePlace } from './rulesReferences';

/**
 * What the cards need to rename and remove named items safely. The page that holds the whole draft provides it, so a
 * rename also reaches the input list and the scenarios, and a removal can see what the scenarios check.
 */
export interface AuthoringNames {
  /** The parts of the module that read this item; it can't be removed while any do. */
  usesOf: (kind: NamedItemKind, name: string) => UsePlace[];
  /** Renames the item at `index` of its list and everything that reads it. */
  rename: (kind: RenameKind, index: number, to: string) => void;
  /** Drops the values the scenarios recorded for an item that was removed. */
  forget: (kind: NamedItemKind | 'rule' | 'decision', name: string) => void;
  /**
   * Changes the logic together with what reads it, for a change that reshapes both, such as the module starting or
   * stopping to make several decisions, which changes what each scenario expects.
   */
  reshape: (change: (content: NamedContent) => NamedContent) => void;
  /** The inputs that hold one of a list of words rather than a number, so a formula reading one is checked as text. */
  textInputs: readonly string[];
  /** The unit of each number input that has one, so a formula that mixes units is pointed out as it is typed. */
  inputUnits: ReadonlyMap<string, string>;
}

/** The message shown beside a name that can't be used, wherever a name is typed. */
export const nameProblemCopy: Record<NameProblem, 'flow.problemName' | 'flow.problemDuplicate'> = {
  name: 'flow.problemName',
  duplicate: 'flow.problemDuplicate',
};

/** The message for a name problem, or nothing when the name is fine. */
export const nameError = (problem: NameProblem | undefined) => problem && t(nameProblemCopy[problem]);

const noInputUnits: ReadonlyMap<string, string> = new Map();

const AuthoringNamesContext = createContext<AuthoringNames | null>(null);

export const AuthoringNamesProvider = AuthoringNamesContext.Provider;

/**
 * The draft's names service, or, for a card shown without the page, one over the logic alone: renames still follow
 * every read in the logic, and nothing else is there to update.
 */
export function useAuthoringNames(
  rules: RulesModel,
  inputNames: string[],
  onChange: (next: RulesModel) => void,
): AuthoringNames {
  const shared = useContext(AuthoringNamesContext);
  return (
    shared ?? {
      usesOf: (kind, name) => usesOf({ rules }, kind, name),
      rename: (kind, index, to) => onChange(renameEverywhere({ rules }, inputNames, kind, index, to).rules),
      forget: () => undefined,
      reshape: (change) => onChange(change({ rules }).rules),
      textInputs: [],
      inputUnits: noInputUnits,
    }
  );
}

/** The service for a card that has no logic of its own to fall back on, such as an input's card. */
export const useSharedAuthoringNames = () => useContext(AuthoringNamesContext);

/**
 * The name box of an item that is already part of the module. A name takes effect only once it can be used, so every
 * formula, check and scenario that reads the item follows it and never points at a half-typed or taken name. Until
 * then the box says why, and leaving the box puts the current name back.
 */
export function NameField({
  label,
  name,
  problem,
  check,
  onRename,
}: {
  label: string;
  name: string;
  /** What the save-time checks find wrong with the name the item has now. */
  problem: NameProblem | undefined;
  /** Why a typed name can't be used, with this item's own name free. */
  check: (name: string) => NameProblem | undefined;
  onRename: (name: string) => void;
}) {
  const [typed, setTyped] = useState<string | null>(null);
  const pending = typed !== null && typed.trim() !== name ? typed.trim() : null;
  const pendingProblem = pending !== null ? (check(pending) ?? (pending === '' ? 'name' : undefined)) : undefined;
  return (
    <TextField
      label={label}
      value={typed ?? name}
      maxLength={ruleLimits.maximumIdentifierLength}
      // Every name is read by something else (a formula, a decision, a group's invariants), and fieldRequirements.ts
      // lists each one as required, so a name field always carries the mark.
      required
      error={
        pendingProblem
          ? nameError(pendingProblem) + ' ' + t('flow.nameKept', { name: name || t('flow.unnamed') })
          : nameError(pending === null ? problem : undefined)
      }
      onChange={(event) => {
        const next = event.target.value.trim();
        if (next !== name && next !== '' && check(next) === undefined) {
          onRename(next);
          setTyped(null);
        } else setTyped(event.target.value);
      }}
      onBlur={() => setTyped(null)}
    />
  );
}

const placeCopy: Record<Exclude<UsePlace['kind'], 'constraint'>, MessageKey> = {
  calculation: 'flow.usedByCalculation',
  rule: 'flow.usedByRule',
  audit: 'flow.usedByAudit',
  input: 'flow.usedByInput',
  scenario: 'flow.usedByScenario',
};

/** One part of the module that reads a name, as a reader finds it on the page. */
export const placeText = (place: UsePlace) =>
  place.kind === 'constraint'
    ? t('flow.usedByConstraint', { number: place.number })
    : t(placeCopy[place.kind], { name: place.name });

/**
 * A removal that first checks what reads the item. When something does, nothing is removed and `notice` lists those
 * parts until they no longer read it or the author dismisses it. Otherwise the item goes, and so do the values the
 * scenarios recorded for it.
 */
export function useGuardedRemove(names: AuthoringNames | null): {
  remove: (kind: NamedItemKind | 'rule', name: string, apply: () => void) => void;
  notice: ReactNode;
} {
  const [refused, setRefused] = useState<{ kind: NamedItemKind; name: string } | null>(null);
  const uses = refused && names ? names.usesOf(refused.kind, refused.name) : [];
  return {
    remove(kind, name, apply) {
      // Rules are read by no formula; their only trace elsewhere is the once-a-day memory a scenario recorded.
      if (kind !== 'rule' && names && names.usesOf(kind, name).length > 0) {
        setRefused({ kind, name });
        return;
      }
      setRefused(null);
      apply();
      names?.forget(kind, name);
    },
    notice:
      refused && uses.length > 0 ? (
        <Notice tone="warning" onDismiss={() => setRefused(null)}>
          <p>{t('flow.removeBlocked', { name: refused.name })}</p>
          <ul className="authoring-uses">
            {uses.map((place) => (
              <li key={placeText(place)}>{placeText(place)}</li>
            ))}
          </ul>
        </Notice>
      ) : null,
  };
}
