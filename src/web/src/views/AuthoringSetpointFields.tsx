import { useEffect, useRef, useState } from 'react';
import { HelpText } from '../components/HelpText';
import { NumberField, TextField } from '../components/FormFields';
import { t } from '../localization';
import { parseSetpointQuantity, setpointQuantity } from './contractManifest';
import type { SetpointLocation } from './contractManifest';

/** A controller setpoint, typed directly: there is no catalogue to pick from, so the module author names the data
 * group, an optional ordinal distinguishing repeated groups, the element within it, and the unit it is stored in.
 * Adding an input, re-pointing one and starting a sample all use these same fields. */
export function SetpointFields({
  group,
  ordinal,
  elementId,
  unit,
  onGroup,
  onOrdinal,
  onElement,
  onUnit,
}: {
  group: string;
  ordinal: string;
  elementId: string;
  unit: string;
  onGroup: (group: string) => void;
  onOrdinal: (ordinal: string) => void;
  onElement: (elementId: string) => void;
  onUnit: (unit: string) => void;
}) {
  return (
    <>
      <TextField
        label={t('flow.setpointGroup')}
        helper={t('flow.setpointGroupHelp')}
        value={group}
        maxLength={64}
        onChange={(event) => onGroup(event.target.value.trim())}
      />
      <NumberField
        label={t('flow.setpointOrdinal')}
        optional
        helper={t('flow.setpointOrdinalHelp')}
        min={0}
        step={1}
        value={ordinal}
        onChange={(event) => onOrdinal(event.target.value)}
      />
      <TextField
        label={t('flow.setpointElement')}
        helper={t('flow.setpointElementHelp')}
        value={elementId}
        maxLength={64}
        onChange={(event) => onElement(event.target.value.trim())}
      />
      <TextField
        label={t('flow.dailyUnit')}
        helper={t('flow.setpointUnitHelp')}
        value={unit}
        maxLength={64}
        onChange={(event) => onUnit(event.target.value)}
      />
    </>
  );
}

const locationOf = (quantity: string): SetpointLocation =>
  parseSetpointQuantity(quantity) ?? { group: '', ordinal: '', elementId: '' };

/**
 * Where an existing setpoint input reads from, editable in place. A change takes effect once the group, element and unit
 * are complete, the way a rename only takes effect once the name is valid, so the draft never holds half a setpoint; until
 * then a line says what it still reads. A change made elsewhere (undo, revert to saved) replaces what is typed here.
 */
export function SetpointLocationFields({
  quantity,
  unit,
  onChange,
}: {
  quantity: string;
  unit: string;
  onChange: (quantity: string, unit: string) => void;
}) {
  const [location, setLocation] = useState(() => locationOf(quantity));
  const [typedUnit, setTypedUnit] = useState(unit);
  // What this card last sent, so the draft echoing it back is not mistaken for a change made elsewhere.
  const sent = useRef({ quantity, unit });
  useEffect(() => {
    if (sent.current.quantity === quantity && sent.current.unit === unit) return;
    sent.current = { quantity, unit };
    setLocation(locationOf(quantity));
    setTypedUnit(unit);
  }, [quantity, unit]);

  const update = (next: SetpointLocation, nextUnit: string) => {
    setLocation(next);
    setTypedUnit(nextUnit);
    const entered = setpointQuantity(next.group, next.ordinal, next.elementId);
    if (!entered || !nextUnit.trim()) return;
    sent.current = { quantity: entered, unit: nextUnit.trim() };
    onChange(entered, nextUnit);
  };
  const complete =
    setpointQuantity(location.group, location.ordinal, location.elementId) !== null && typedUnit.trim() !== '';

  return (
    <>
      <SetpointFields
        group={location.group}
        ordinal={location.ordinal}
        elementId={location.elementId}
        unit={typedUnit}
        onGroup={(group) => update({ ...location, group }, typedUnit)}
        onOrdinal={(ordinal) => update({ ...location, ordinal }, typedUnit)}
        onElement={(elementId) => update({ ...location, elementId }, typedUnit)}
        onUnit={(next) => update(location, next)}
      />
      {!complete && <HelpText>{t('flow.setpointIncomplete', { quantity, unit })}</HelpText>}
    </>
  );
}
