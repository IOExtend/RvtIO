// Computes the types of a Revit family in a page from the data RvtIO describes the family with. It is the twin of the C# of
// RvtIO: ElementMeshes.ComputeShape and AppendFace, FamilySolver, FamilyContourChecks, FamilyExtrusionBuilder,
// FamilyRevolutionBuilder, FamilySweepBuilder, FamilyNested, FamilyCutForms and GeTess. A change there is made here too:
// FamilyTypeProgramTests runs both on the same families and compares the refusals, the materials, the triangles and the
// corners.
(() => {
  'use strict';

  const TOLERANCE = 1e-6; // feet
  const ROUNDING = 1e-9; // feet: what a number may differ from its stored value by and still be the same
  const SLOPE_LIMIT = 1e-9; // the cosine below which an angle is a right angle, where a slope has no tangent
  const HALF_TURN = 1e-9; // the distance from half a turn (radians) within which an angle is one
  // Whether a span (the angle between the ends of an arc) is one the arc keeps its ends on the saved side with.
  const spanKept = (saved, span) => (saved > Math.PI + HALF_TURN
    ? span >= Math.PI + HALF_TURN && span < 2 * Math.PI - HALF_TURN : span > 0 && span <= Math.PI - HALF_TURN);
  const FACETS = 18; // the facets the file cuts a turn of a revolution into
  const PROFILE_FACETS = 60; // at most, for a turn of an arc of a profile of a revolution when shown: 6 degrees
  const MESHER_TOLERANCE = -1e-10;
  const MAX_ADDED_ARRAY = 100; // the most members of an array that goes past its stored ones (FamilyArrayPlace.MaxExtendedMembers)
  const MAX_VOID_EXTENT = 1e6; // the furthest a corner of a placed void may be from the origin, in feet (FamilyCutForms.MaxVoidExtent)
  const START_CAP = 0;
  const END_CAP = 1;
  const SIDE = 2;

  const refusal = (code, detail) => ({ refusal: { code, detail: String(detail) } });
  // Keep element IDs for the solver retry without changing the answer the page receives.
  const conflictsOf = new WeakMap();
  const refusalOfIds = (code, ids) => {
    const distinct = new Set(ids);
    const result = refusal(code, [...distinct].sort((a, b) => a - b).join(', '));
    if (code === 'inconsistent') conflictsOf.set(result, distinct);
    return result;
  };
  const keyOf = (kind, loop, segment) => `${kind} ${loop} ${segment}`;
  const SWEEP_KEY = keyOf(SIDE, -1, -1); // every face of a sweep is of one style
  const isShown = (parameter, values) => parameter === null || (values.has(parameter) && values.get(parameter) !== 0);
  // A placed instance: its visibility parameter, and the count of the array it is a member of (data written before there were
  // arrays has none). A count the file does not store the members for is refused in C#.
  // The forms of a model that a type shows: those it does not hide, each revolution turned to the angles it gives.
  // A void shows nothing of its own: its geometry is required only while a combination that cuts with it is shown.
  const shownOf = (whole, values) => {
    // A void that the type does not let cut is no part of its combination and shows nothing (data written before there were
    // any has no such parameters).
    const uncut = new Set(Object.entries(whole.cuts ?? {}).filter(([, parameter]) => values.get(parameter) === 0).map(([id]) => Number(id)));
    const model = uncut.size === 0 ? whole : {
      ...whole,
      extrusions: whole.extrusions.filter((form) => !uncut.has(form.id)),
      revolutions: whole.revolutions.filter((form) => !uncut.has(form.id)),
      sweeps: whole.sweeps.filter((form) => !uncut.has(form.id)),
      combinations: (whole.combinations ?? []).map((combination) => ({
        ...combination,
        members: combination.members.filter((member) => !uncut.has(member)),
        voids: (combination.voids ?? []).filter((member) => !uncut.has(member)),
      })),
    };
    const visible = new Set();
    for (const form of [...model.extrusions, ...model.revolutions, ...model.sweeps])
      if (isShown(form.visibility, values)) visible.add(form.id);
    // A member the file stores whole shows with its combination (data written before there were any has none).
    for (const id of Object.keys(model.frozen ?? {})) visible.add(Number(id));
    const combinations = model.combinations ?? [];
    const cutters = new Set(combinations.flatMap((combination) => combination.voids ?? []));
    const required = new Set();
    for (const combination of combinations)
      if (combination.members.every((member) => visible.has(member)))
        for (const part of combination.voids ?? []) required.add(part);
    const shown = (form) => visible.has(form.id) && (!cutters.has(form.id) || required.has(form.id));
    return {
      ...model,
      extrusions: model.extrusions.filter(shown),
      revolutions: model.revolutions.filter(shown).map((revolution) => turnedBy(revolution, values)),
      sweeps: model.sweeps.filter(shown),
    };
  };
  // The solids of a combination each with a void that is not taken off them, by their numbers among its solids and its voids; the
  // data names them only where there are any.
  const sparedOf = ({ members, voids, spared = [] }) => {
    const solids = members.filter((member) => !voids.includes(member));
    const pairs = [];
    for (let i = 0; i < spared.length; i += 2) pairs.push([solids.indexOf(spared[i]), voids.indexOf(spared[i + 1])]);
    return pairs.filter(([solid, hole]) => solid >= 0 && hole >= 0);
  };
  const placementShown = (placement, values) => isShown(placement.visibility, values)
    && (placement.array === undefined || values.get(placement.array.count) > placement.array.index);

  // The basis of an instance turned by an angle in the plane of two axes, from the first towards the second (FamilyBasisTurn.About).
  const turnedAbout = (basis, across, normal, angle, snap = true) => {
    let cos = Math.cos(angle);
    let sin = Math.sin(angle);
    // A quarter turn lays the axes on axes exactly.
    if (snap && Math.abs(sin) <= 1e-9) sin = 0;
    if (snap && Math.abs(cos) <= 1e-9) cos = 0;
    return basis.map((image) => {
      const turned = [...image];
      turned[across] = cos * image[across] - sin * image[normal];
      turned[normal] = sin * image[across] + cos * image[normal];
      return turned;
    });
  };

  // The basis of an instance that stands on a cap of a revolution whose angle a parameter gives (FamilyStandTurn.Turned): it turns
  // about the axis of the revolution by the change of that angle from the one the file stores, or the type has none of it.
  const turnedBasis = (placement, values, positions, stored) => {
    const { turn } = placement;
    for (const parameter of [turn.start, turn.end, turn.lineParameter ?? null]) {
      if (parameter !== null && !values.has(parameter)) return refusal('underdetermined', parameter);
    }
    const start = turn.start !== null ? values.get(turn.start) : turn.startStored;
    const end = turn.end !== null ? values.get(turn.end) : turn.endStored;
    // The caps are numbered for a turn that runs from the start angle up to the end angle, or, for an instance off the axis, down
    // from it (seen so); a type that reverses the way the file runs the turn is not known.
    const span = turn.frame === undefined ? end - start : (end - start) * Math.sign(turn.endStored - turn.startStored);
    if (!(span > TOLERANCE && span <= 2 * Math.PI + TOLERANCE)) return refusal('unsupported-construct', `sweep of ${turn.revolution}`);
    // A whole turn has no cap to stand on.
    if (span >= 2 * Math.PI - TOLERANCE) {
      return refusal('unsupported-construct', `whole turn of revolution ${turn.revolution} that holds an instance`);
    }
    const angle = turn.factor * (turn.atEnd ? end - turn.endStored : start - turn.startStored);
    if (turn.fixed.some((variable) => !(turn.frame ?? []).includes(variable) && !(Math.abs(positions[variable] - stored[variable]) <= TOLERANCE))) {
      return refusal('unsupported-construct', `turn of revolution ${turn.revolution} that holds an instance`);
    }
    if (turn.frame === undefined) return { basis: turnedAbout(placement.basis, turn.across, turn.normal, angle) };
    const [originAcross, originNormal, axisAcross, axisNormal] = turn.frame;
    // The label of the line the instance is aligned to turns against the basis (FamilyStandTurn.Turned).
    if (turn.lineParameter !== undefined) {
      const label = values.get(turn.lineParameter);
      const cap = turn.atEnd ? end : start;
      const capStored = turn.atEnd ? turn.endStored : turn.startStored;
      // Allow only roundoff in the angle differences: a small mismatch can open a large gap along the line.
      const roundoff = 4 * Number.EPSILON * Math.max(Math.abs(label), Math.abs(turn.lineStored), Math.abs(cap), Math.abs(capStored));
      if (!(Number.isFinite(label) && label >= 0 && Math.abs(label - turn.lineStored + angle) <= roundoff)) {
        return refusal('unsupported-construct', `angle ${turn.lineParameter} that turns a line of an instance`);
      }
    }
    if (turn.lineStart !== undefined && angle !== 0
      && !(Math.abs(positions[turn.lineStart[0]] - positions[axisAcross]) <= TOLERANCE
        && Math.abs(positions[turn.lineStart[1]] - positions[axisNormal]) <= TOLERANCE)) {
      return refusal('unsupported-construct', `turn of revolution ${turn.revolution} that holds an instance`);
    }
    if (!(Math.abs(positions[originAcross] - positions[axisAcross] - (stored[originAcross] - stored[axisAcross])) <= TOLERANCE
      && Math.abs(positions[originNormal] - positions[axisNormal] - (stored[originNormal] - stored[axisNormal])) <= TOLERANCE)) {
      return refusal('unsupported-construct', `turn of revolution ${turn.revolution} that holds an instance`);
    }
    // The origin and basis turn without snapping to match the cap (FamilyBasisTurn.Point).
    const radius = placement.origin.map((variable) => positions[variable]);
    radius[turn.across] -= positions[axisAcross];
    radius[turn.normal] -= positions[axisNormal];
    const about = turnedAbout([radius], turn.across, turn.normal, angle, false)[0];
    about[turn.across] += positions[axisAcross];
    about[turn.normal] += positions[axisNormal];
    return { basis: turnedAbout(placement.basis, turn.across, turn.normal, angle, false), origin: about };
  };

  // The basis of an instance turned by a labelled angle to a line (FamilyAngleTurn.Turned): it turns in the plane it stands on by
  // the change of the label from the angle the file stores, within a quarter turn unless it follows a directed ray.
  const spunBasis = (placement, values) => {
    const { spin } = placement;
    if (!values.has(spin.parameter)) return refusal('underdetermined', spin.parameter);
    const value = values.get(spin.parameter);
    const angle = spin.factor * (value - spin.stored);
    if (!(value > 0 && value < Math.PI && (spin.directed || Math.abs(angle) < Math.PI / 2 - 1e-6))) {
      return refusal('unsupported-construct', `angle ${spin.parameter} that turns an instance`);
    }
    return { basis: turnedAbout(placement.basis, spin.across, spin.normal, angle) };
  };

  // The basis of an instance that stands along a leg whose angle a label gives (FamilyLegTurn.Turned): it turns by the change of the
  // label from the angle the file stores, or the type has none of it.
  const legBasis = (placement, values) => {
    const { leg } = placement;
    if (!values.has(leg.parameter)) return refusal('underdetermined', leg.parameter);
    const value = values.get(leg.parameter);
    if (!(value > 0 && value < Math.PI)) return refusal('inconsistent', leg.parameter);
    // A leg no longer than the instance is deep has no place for it along the leg.
    const run = leg.run ?? leg.length;
    if (!values.has(run)) return refusal('underdetermined', run);
    if (!(values.get(run) > (leg.run === undefined ? leg.back : 0))) return refusal('inconsistent', run);
    // A plane that lies off the leg has nowhere to stand.
    if (leg.off !== undefined) {
      if (!values.has(leg.off)) return refusal('underdetermined', leg.off);
      if (!(Math.abs(values.get(leg.off)) <= 1e-6)) return refusal('inconsistent', leg.off);
    }
    return { basis: turnedAbout(placement.basis, leg.across, leg.normal, leg.factor * (value - leg.stored)) };
  };

  // The rotation that takes the stand of an instance as the file stores it to its stand in a type (FamilyNested.RotationBetween), row
  // by row: empty where they are one, null where either is no rotation or the motion between them is a mirror, which no rigid motion
  // carries.
  const rotationBetween = (saved, stood) => {
    const isRotation = (basis) => basis.length === 3 && basis.every((image) => image.length === 3)
      && [0, 1, 2].every((i) => [0, 1, 2].every((j) => Math.abs(
        basis[i][0] * basis[j][0] + basis[i][1] * basis[j][1] + basis[i][2] * basis[j][2] - (i === j ? 1 : 0)) <= 1e-9));
    if (!isRotation(saved) || !isRotation(stood)) return null;
    if (saved.every((image, k) => image.every((value, i) => value === stood[k][i]))) return [];
    const motion = [0, 1, 2].map((row) => [0, 1, 2].map((column) => [0, 1, 2].reduce((sum, k) => sum + stood[k][row] * saved[k][column], 0)));
    const det = motion[0][0] * (motion[1][1] * motion[2][2] - motion[1][2] * motion[2][1])
      - motion[0][1] * (motion[1][0] * motion[2][2] - motion[1][2] * motion[2][0])
      + motion[0][2] * (motion[1][0] * motion[2][1] - motion[1][1] * motion[2][0]);
    return det > 0 ? motion.flat() : null;
  };

  // ---- The relations (FamilySolver): the coefficients are eliminated as fractions of whole numbers; a double is one exactly.

  const gcd = (a, b) => {
    if (a < 0n) a = -a;
    if (b < 0n) b = -b;
    while (b !== 0n) [a, b] = [b, a % b];
    return a;
  };
  const fraction = (n, d) => {
    let common = gcd(n, d);
    if (d < 0n) common = -common;
    return { n: n / common, d: d / common };
  };
  const add = (a, b) => fraction(a.n * b.d + b.n * a.d, a.d * b.d);
  const negate = (a) => fraction(-a.n, a.d);
  const multiply = (a, b) => fraction(a.n * b.n, a.d * b.d);
  const divide = (a, b) => fraction(a.n * b.d, a.d * b.n);
  const numberOf = (a) => Number(a.n) / Number(a.d);
  // Doubling a double is exact, and a finite one is whole after at most 1074 doublings.
  const fractionOf = (value) => {
    if (!Number.isFinite(value)) throw new RangeError(`A coefficient must be finite: ${value}`);
    let d = 1n;
    for (; !Number.isInteger(value); value *= 2) d *= 2n;
    return fraction(BigInt(value), d);
  };

  const addTo = (row, variable, value) => {
    const present = row.coefficients.get(variable);
    if (present !== undefined) value = add(present, value);
    if (value.n === 0n) row.coefficients.delete(variable);
    else row.coefficients.set(variable, value);
  };
  // A row may carry its right side as the exact fraction it is (`exact`), then `right` is the double nearest it.
  const subtract = (row, other, factor) => {
    for (const [variable, value] of other.coefficients) addTo(row, variable, negate(multiply(factor, value)));
    if (row.exact != null && other.exact != null) {
      row.exact = add(row.exact, negate(multiply(factor, other.exact)));
      row.right = numberOf(row.exact);
    } else {
      row.right -= numberOf(factor) * other.right;
      row.exact = null;
    }
  };

  const usedByExtrusion = (extrusion) => {
    const used = [];
    const blend = extrusion.blend ?? null;
    for (const loop of blend === null ? extrusion.loops : [...extrusion.loops, ...blend.loops]) {
      for (const vertex of loop) {
        for (let axis = 0; axis < 3; axis++) if (extrusion.axis !== axis) used.push(vertex[axis]);
      }
    }
    for (const loop of [...(extrusion.arcs ?? []), ...(blend?.arcs ?? [])]) {
      for (const arc of loop) if (arc !== null) used.push(arc[0], arc[1], arc[2], ...arc.slice(7));
    }
    used.push(extrusion.start, extrusion.end);
    return used;
  };
  const usedByRevolution = (revolution) => {
    const used = [];
    for (const loop of [...revolution.loops, ...(revolution.gaps ?? [])]) {
      for (const vertex of loop) {
        for (let axis = 0; axis < 3; axis++) if (revolution.normal !== axis) used.push(vertex[axis]);
      }
    }
    for (const loop of revolution.arcs ?? []) {
      for (const arc of loop) if (arc !== null) used.push(arc[0], arc[1], arc[2], ...arc.slice(7));
    }
    used.push(revolution.planePosition, revolution.axisPosition);
    if (revolution.axisAlong !== undefined) used.push(revolution.axisAlong);
    return used;
  };
  // The path whole, the corners of the profile but for the coordinate along the segment it is drawn on.
  // The places of the forms kept as the file stores them (FamilySolver.UsedByStored); data written before there were any has none.
  // The places of the lines that part the painted faces of a combination.
  const paintPlaces = (form) => (form.paint ?? []).flatMap((paint) => paint.lines.flatMap((line) => [...line.from, ...line.to]));
  const usedByKept = (model) => (model.kept ?? []).flatMap((form) => form.variables);

  const usedBySweep = (sweep) => {
    const used = sweep.path.flat();
    for (const radius of sweep.bends ?? []) if (radius >= 0) used.push(radius);
    // The line a leg along no axis lies on places the corners of that leg.
    for (const slant of sweep.slants ?? []) if (slant !== null) used.push(...slant[0].flat(), ...(slant.length > 4 ? [...slant[4][0], slant[4][1]] : []));
    if (sweep.turn) used.push(sweep.turn.radius, sweep.turn.angle);
    if ((sweep.profileAt ?? -1) >= 0) used.push(sweep.profileAt);
    const along = sweep.steps[sweep.on][0];
    for (const vertex of [...sweep.loops.flat(), ...sweep.gaps.flat()]) {
      for (let axis = 0; axis < 3; axis++) if (axis !== along) used.push(vertex[axis]);
    }
    for (const loop of sweep.arcs ?? []) {
      for (const arc of loop) if (arc !== null) used.push(arc[0], arc[1], arc[2], ...arc.slice(7));
    }
    return used;
  };

  // Maximise the smallest radius by simplex until it is positive. Each radius is the minimum plus a
  // nonnegative slack (keys after the model variables). Initially the smallest has zero slack.
  const fitRadii = (radii, positions) => {
    const count = positions.length;
    const minimum = radii.reduce((a, b) => b.right < a.right ? b : a);
    addTo(minimum, count, fractionOf(1));
    const basis = new Map();
    for (const row of radii) {
      if (row === minimum) continue;
      subtract(row, minimum, fractionOf(1));
      basis.set(count + basis.size + 1, row);
    }
    while (minimum.right <= TOLERANCE) {
      // Free coordinates can move either way. Break ties by variable index (Bland's rule).
      let enter = Infinity;
      for (const [key, value] of minimum.coefficients) {
        if (key < count || numberOf(value) < 0) enter = Math.min(enter, key);
      }
      if (enter === Infinity) return;
      const gain = -numberOf(minimum.coefficients.get(enter));
      let leave = -1, limit = Infinity;
      for (const [key, row] of basis) {
        const term = row.coefficients.get(enter);
        if (key < count || term === undefined || numberOf(term) * gain <= 0) continue;
        const step = Math.max(0, row.right) / Math.abs(numberOf(term));
        if (step < limit || (step === limit && key < leave)) {
          leave = key;
          limit = step;
        }
      }
      if (leave < 0) {
        const step = (1 - minimum.right) / gain;
        if (enter < count) positions[enter] += step;
        for (const row of basis.values()) {
          const term = row.coefficients.get(enter);
          if (term !== undefined) row.right -= numberOf(term) * step;
        }
        break;
      }
      const pivot = basis.get(leave);
      basis.delete(leave);
      addTo(pivot, leave, fractionOf(1));
      const divisor = pivot.coefficients.get(enter);
      for (const [key, value] of pivot.coefficients) pivot.coefficients.set(key, divide(value, divisor));
      pivot.right /= numberOf(divisor);
      for (const row of [...basis.values(), minimum]) {
        const factor = row.coefficients.get(enter);
        if (factor !== undefined) subtract(row, pivot, factor);
      }
      pivot.coefficients.delete(enter);
      basis.set(enter, pivot);
    }
    for (const [key, row] of basis) if (key < count) positions[key] += row.right;
  };

  // A line that holds an end of an arc is the last resort (FamilySolver): it is used only for the values that are not solved
  // without it.
  const solve = (model, values, keepStored = false) => {
    const solution = solved(model, values);
    // Only what is refused for lacking a place is looked at again, so that no type that is computed now changes.
    if (keepStored && solution.refusal?.code === 'underdetermined') {
      const kept = attempt(model, values, false, true);
      if (!kept.refusal) return kept;
      // A type that moves what the places it leaves free are tied to keeps the oldest element of each group where it is.
      if (model.holds?.length) {
        const anchored = [...model.anchored];
        for (const variable of model.holds) anchored[variable] = true;
        const held = attempt({ ...model, anchored }, values, false, true);
        if (!held.refusal) return held;
      }
    }
    return solution;
  };

  const solved = (model, values) => {
    const solution = attempt(model, values, false);
    // The right sides are doubles, and the sines and cosines of the sides of a polygon are no exact numbers: a row whose pivot
    // they leave nearly 0 turns its right side into noise. Only what is refused as inconsistent is eliminated again, with the
    // right sides as exact as the coefficients, so that no other result changes in its last bit.
    if (solution.refusal?.code !== 'inconsistent') return solution;
    const again = attempt(model, values, true);
    if (again.refusal?.code !== 'inconsistent') return again;
    // The shapes the model keeps for arcs that nothing else gives one contradict each other where the ends of such an arc move
    // apart. Keep the shapes of arcs not implicated by the exact solve: those relations can be the only ones placing their ends.
    const conflicts = conflictsOf.get(again);
    const conflictingShape = (equation) => equation.keepsShape && conflicts?.has(equation.source);
    if (!model.equations.some(conflictingShape)) return solution;
    const relaxed = attempt({ ...model, equations: model.equations.filter((equation) => !conflictingShape(equation)) }, values, false);
    return relaxed.refusal ? solution : relaxed;
  };

  // A loaded family. A host may read any place of it: one that depends on a choice nothing shows is no place it can read
  // (FamilyNested.Solve).
  const solveLoaded = (shape, values) => {
    const solution = solve(shape, values);
    return !solution.refusal && (shape.places ?? []).some((variable) => solution.unsettled.has(variable))
      ? refusal('underdetermined', 'a place of the loaded family') : solution;
  };

  const attempt = (model, values, exact, keepStored = false) => {
    // The guides take no part in choosing: the solution is found without them, retries included, and they are looked at once, on
    // the one chosen. A guide that is not met refuses the type; another solution is never looked for to meet it.
    const chosen = (found, alongLines, centres) =>
      found.refusal || !(model.guides ?? []).length ? found : solveOnce(model, values, alongLines, centres, true, exact, keepStored);
    const first = solveOnce(model, values, false, false, false, exact, keepStored);
    if (!first.refusal || !(model.arcEnds ?? []).some((end) => end[5] === null)) return chosen(first, false, false);
    const solution = solveOnce(model, values, true, false, false, exact, keepStored);
    // The centre of a circle that the relations leave one coordinate of is looked for only in a model that is refused for
    // lacking it, so that nothing a type is computed with now changes.
    if (solution.refusal?.code !== 'underdetermined') return chosen(solution, true, false);
    const through = solveOnce(model, values, true, true, false, exact, keepStored);
    return through.refusal ? solution : chosen(through, true, true);
  };

  // A number that is not finite has no exact value.
  const exactly = (value) => (Number.isFinite(value) ? fractionOf(value) : null);

  // The sine or the cosine of the label of a turn (FamilySolver.Turned): a label within SLOPE_LIMIT of a right angle is one, whose
  // cosine is 0 and not the 6e-17 that the nearest double to half a pi has.
  const turned = (angle, sine) => (Math.abs(angle - Math.PI / 2) <= SLOPE_LIMIT ? (sine ? 1 : 0) : sine ? Math.sin(angle) : Math.cos(angle));

  const solveOnce = (model, values, alongLines, centres, guides = false, exact = false, keepStored = false) => {
    const targets = [];
    // The tangent a slope takes in this type, where a label gives it; null where the coefficients stand.
    const tangents = [];
    // A leg that a label turns runs nowhere the file shows at an angle or a length that no leg has.
    for (const [angle, length] of model.turnedLegs ?? []) {
      if (values.has(angle) && !(values.get(angle) > 0 && values.get(angle) < Math.PI)) return refusalOfIds('unsupported-construct', [angle]);
      if (values.has(length) && !(values.get(length) > 0)) return refusalOfIds('unsupported-construct', [length]);
    }
    for (const equation of model.equations) {
      // A relation along a line a label turns has its right side times the cosine or the sine of that label.
      let scale = 1;
      if (equation.trig !== undefined) {
        if (!values.has(equation.trig)) return refusalOfIds('underdetermined', [equation.trig]);
        scale = turned(values.get(equation.trig), equation.sine === true);
      }
      if (equation.parameter === null) targets.push(equation.constant * scale);
      else if (values.has(equation.parameter)) {
        targets.push((equation.sign * values.get(equation.parameter) + (equation.trig !== undefined ? equation.constant : 0)) * scale);
      } else return refusalOfIds('underdetermined', [equation.parameter]);
      if (equation.slope === undefined) {
        tangents.push(null);
        continue;
      }
      if (!values.has(equation.slope)) return refusalOfIds('underdetermined', [equation.slope]);
      const angle = values.get(equation.slope);
      // Only an angle between zero and a half turn, on the side of a right angle that the file saved it on, and not a right angle
      // (a line straight up has no tangent), gives a slope; a label that is not a number gives none. The sine and the cosine of an
      // arc's turn (fn 1 and 2) are taken up to a right angle (as FamilySolver.SlopeScale).
      if (equation.fn === undefined) {
        if (!(angle > 0 && angle < Math.PI && (angle > Math.PI / 2) === equation.obtuse && Math.abs(Math.cos(angle)) > SLOPE_LIMIT))
          return refusalOfIds('inconsistent', [equation.source]);
        tangents.push(Math.abs(Math.tan(angle)));
      } else {
        if (!(angle > 0 && angle <= Math.PI / 2 + SLOPE_LIMIT)) return refusalOfIds('inconsistent', [equation.source]);
        tangents.push(turned(angle, equation.fn === 1));
      }
    }
    // The coefficient of the term `index` of a relation: of a slope a label gives, those after the first two are the tangent, with
    // the sign the file draws the line leaning.
    const weighed = (e, index, coefficient) => (tangents[e] !== null && index >= 2 ? Math.sign(coefficient) * tangents[e] : coefficient);
    const pivots = new Map(); // reduced: each row holds its own pivot, with 1, and free variables
    const reduce = (row) => {
      for (const variable of [...row.coefficients.keys()].filter((key) => pivots.has(key))) {
        subtract(row, pivots.get(variable), row.coefficients.get(variable));
      }
      return row;
    };
    const reduced = (e) => {
      const row = { coefficients: new Map(), right: targets[e], exact: exact ? exactly(targets[e]) : null };
      for (const [index, [variable, saved]] of model.equations[e].terms.entries()) {
        const coefficient = weighed(e, index, saved);
        if (model.anchored[variable]) {
          row.right -= coefficient * model.stored[variable];
          const c = exactly(coefficient);
          const stored = exactly(model.stored[variable]);
          row.exact = row.exact != null && c !== null && stored !== null ? add(row.exact, negate(multiply(c, stored))) : null;
        } else addTo(row, variable, fractionOf(coefficient));
      }
      if (row.exact != null) row.right = numberOf(row.exact);
      return reduce(row);
    };
    const hold = (row) => {
      // A row left without variables repeats or contradicts the others: the check of the equations tells which.
      if (row.coefficients.size === 0) return;
      let pivot = Infinity;
      for (const variable of row.coefficients.keys()) pivot = Math.min(pivot, variable);
      const divisor = row.coefficients.get(pivot);
      for (const [variable, value] of row.coefficients) row.coefficients.set(variable, divide(value, divisor));
      if (row.exact != null) {
        row.exact = divide(row.exact, divisor);
        row.right = numberOf(row.exact);
      } else row.right /= numberOf(divisor);
      for (const other of pivots.values()) {
        const factor = other.coefficients.get(pivot);
        if (factor !== undefined) subtract(other, row, factor);
      }
      pivots.set(pivot, row);
    };

    const determined = (variable) => model.anchored[variable] || pivots.get(variable)?.coefficients.size === 1;
    const valueOf = (variable) => (model.anchored[variable] ? model.stored[variable] : pivots.get(variable).right);
    const place = (variable, value) =>
      hold(reduce({ coefficients: new Map([[variable, fraction(1n, 1n)]]), right: value, exact: exact ? exactly(value) : null }));
    const arcEnds = model.arcEnds ?? [];
    // Whether a label gives a side its slope: the side turns in the types, and with it every line the relations hold an end of an
    // arc on through it, whether the end is on that side or tied to it by other relations.
    const turning = model.equations.some((equation) => equation.slope !== undefined && equation.fn === undefined);
    // The line the relations hold an end of an arc on, when they leave its two coordinates one variable t to move with:
    // u = u0 + u1*t and v = v0 + v1*t. A variable no relation places is its own t.
    const lineOf = (u, v) => {
      let free = null;
      const along = (variable) => {
        let own = variable;
        let constant = 0;
        let slope = 1;
        const row = pivots.get(variable);
        if (row !== undefined) {
          const rest = [...row.coefficients].filter(([key]) => key !== variable);
          if (rest.length !== 1) return null;
          own = rest[0][0];
          constant = row.right;
          slope = -numberOf(rest[0][1]);
        }
        if (free !== null && free !== own) return null;
        free = own;
        return { constant, slope };
      };
      const alongU = along(u);
      if (alongU === null) return null;
      const alongV = along(v);
      if (alongV === null) return null;
      return { free, u0: alongU.constant, u1: alongU.slope, v0: alongV.constant, v1: alongV.slope };
    };
    // An end that only a line holds is where the line meets its circle: the meeting nearest to where the end was from the centre
    // as saved (as for an end a line cuts), which has no side to go to when both are as near.
    const placeOnLine = (line, u, v, centreU, centreV, radiusOf, source) => {
      const radius = valueOf(radiusOf);
      const du = line.u0 - valueOf(centreU);
      const dv = line.v0 - valueOf(centreV);
      const length = Math.sqrt(line.u1 * line.u1 + line.v1 * line.v1);
      const distance = Math.abs(du * line.v1 - dv * line.u1) / length;
      // False for a value that is not a number too: the line misses the circle.
      if (!(distance <= radius + TOLERANCE)) {
        return refusalOfIds('inconsistent', [source]);
      }
      // Measure from the closest point so a distant intercept cannot cancel the chord in the discriminant.
      const closest = -(line.u1 * du + line.v1 * dv) / length;
      // At a tangent the square root amplifies a few rounding errors into two distinct meetings.
      const gap = radius - distance;
      const roundoff = 8 * Number.EPSILON * Math.max(radius, distance);
      const halfChord = gap <= roundoff ? 0 : Math.sqrt(gap * (radius + distance));
      const first = (closest - halfChord) / length;
      const second = (closest + halfChord) / length;
      const savedU = model.stored[u] - model.stored[centreU];
      const savedV = model.stored[v] - model.stored[centreV];
      const away = (t) => {
        const fromU = du + line.u1 * t - savedU;
        const fromV = dv + line.v1 * t - savedV;
        return Math.sqrt(fromU * fromU + fromV * fromV);
      };
      const near = away(first);
      const far = away(second);
      if (Math.abs(near - far) <= TOLERANCE && halfChord > TOLERANCE) return refusalOfIds('underdetermined', [source]);
      place(line.free, near <= far ? first : second);
      return null;
    };
    // Places the ends of arcs whose circle is known and that the relations leave free on one coordinate, or on both when the
    // sketch holds them at their angle, or on a slanted line (lineOf), as long as that places more: what an end places follows it. When the relations leave
    // the radius of an arc free, and place both its ends, one of them held at its angle, the circle is the one through them
    // that has that direction at the held end: from the centre c = held - r*(cos, sin) and |other - c| = r, so that
    // r = -|d|^2 / (2*d*(cos, sin)) for d = other - held. It is looked for only once the weak relations have held what they
    // can, as they may place the radius themselves.
    const placeArcEnds = (throughEnds) => {
      for (let placed = true; placed;) {
        placed = false;
        // The first end that only a line holds. It waits until nothing else places more, as another end may fix one of its
        // coordinates.
        let waiting = null;
        for (const [u, v, centreU, centreV, radiusOf, angle, source, span] of arcEnds) {
          // An end its span places is the centre plus the radius at the angle the span gives, once those are known.
          if (span !== undefined) {
            if (!determined(centreU) || !determined(centreV) || !determined(radiusOf) || !determined(span[0])
                || (determined(u) && determined(v))) continue;
            const at = span[1] + span[2] * valueOf(span[0]);
            const reach = valueOf(radiusOf);
            if (!determined(u)) place(u, valueOf(centreU) + reach * Math.cos(at));
            if (!determined(v)) place(v, valueOf(centreV) + reach * Math.sin(at));
            placed = true;
            continue;
          }
          if (throughEnds && angle !== null && !determined(radiusOf) && determined(u) && determined(v)) {
            const free = arcEnds.find((other) => other[5] === null && other[4] === radiusOf && other[6] === source);
            if (free !== undefined && determined(free[0]) && determined(free[1])) {
              const dU = valueOf(free[0]) - valueOf(u);
              const dV = valueOf(free[1]) - valueOf(v);
              const along = dU * Math.cos(angle) + dV * Math.sin(angle);
              if (Math.abs(along) > TOLERANCE) {
                // Below zero where the circle lies behind the held end: the end that is free is then not on it, as the check of the
                // ends below finds.
                place(radiusOf, -(dU * dU + dV * dV) / (2 * along));
                placed = true;
                continue;
              }
            }
          }
          // A circle whose ends the relations place and whose centre they place in one coordinate only is the one through its two ends
          // about that coordinate: the other coordinate is as far from each end, and the radius follows.
          if (centres && throughEnds && angle === null && determined(u) && determined(v) && !determined(radiusOf)
              && determined(centreU) !== determined(centreV)) {
            const twin = arcEnds.find((other) => (other[0] !== u || other[1] !== v) && other[5] === null && other[7] === undefined
              && other[6] === source && other[4] === radiusOf && other[2] === centreU && other[3] === centreV
              && determined(other[0]) && determined(other[1]));
            if (twin !== undefined) {
              const knownU = determined(centreU);
              const [a0, b0, a1, b1, heldCentre, openCentre] = knownU
                ? [valueOf(u), valueOf(v), valueOf(twin[0]), valueOf(twin[1]), centreU, centreV]
                : [valueOf(v), valueOf(u), valueOf(twin[1]), valueOf(twin[0]), centreV, centreU];
              const between = b1 - b0;
              // Two ends level across the free coordinate leave the centre anywhere along it.
              if (!(Math.abs(between) > TOLERANCE)) return refusalOfIds('underdetermined', [source]);
              const d0 = a0 - valueOf(heldCentre);
              const d1 = a1 - valueOf(heldCentre);
              // Solve relative to the first end, so distant coordinates do not cancel the chord in the squared terms.
              const fromStart = between / 2 + (a1 - a0) * (d1 + d0) / (2 * between);
              // The centre stays on the side of the chord it is saved on: across it the circle runs the other way round.
              const [alongStart, acrossStart, alongEnd, acrossEnd] = knownU ? [u, v, twin[0], twin[1]] : [v, u, twin[1], twin[0]];
              const savedSide = (model.stored[alongEnd] - model.stored[alongStart]) * (model.stored[openCentre] - model.stored[acrossStart])
                - (model.stored[acrossEnd] - model.stored[acrossStart]) * (model.stored[heldCentre] - model.stored[alongStart]);
              const newSide = (a1 - a0) * fromStart - between * (valueOf(heldCentre) - a0);
              if (!(savedSide * newSide > 0)) return refusalOfIds('underdetermined', [source]);
              place(openCentre, b0 + fromStart);
              place(radiusOf, Math.sqrt(d0 * d0 + fromStart * fromStart));
              placed = true;
              continue;
            }
          }
          // A centre with one coordinate left free, of a circle whose radius is known and whose end that no angle holds is placed by
          // the relations: the centre is that far from the end across the known coordinate, on the side of the end the centre is
          // saved on. Only once the weak relations have held what they can, as they may place the centre.
          if (centres && throughEnds && angle === null && determined(u) && determined(v) && determined(radiusOf)
              && determined(centreU) !== determined(centreV)) {
            const [endAlong, endAcross, centreAlong, centreAcross] = determined(centreU) ? [u, v, centreU, centreV] : [v, u, centreV, centreU];
            const reach = valueOf(radiusOf);
            const distance = valueOf(endAlong) - valueOf(centreAlong);
            if (!(Math.abs(distance) <= reach + TOLERANCE)) return refusalOfIds('inconsistent', [source]);
            const depth = Math.sqrt(Math.max(0, reach * reach - distance * distance));
            const side = model.stored[endAcross] - model.stored[centreAcross];
            if (!(Math.abs(side) > TOLERANCE) && depth > TOLERANCE) return refusalOfIds('underdetermined', [source]);
            place(centreAcross, valueOf(endAcross) - Math.sign(side) * depth);
            placed = true;
            continue;
          }
          if (!determined(centreU) || !determined(centreV) || !determined(radiusOf)) continue;
          const knowsU = determined(u);
          const knowsV = determined(v);
          if (knowsU && knowsV) continue;
          if (angle === null && !knowsU && !knowsV) {
            const line = alongLines && waiting === null ? lineOf(u, v) : null;
            if (line !== null) waiting = [line, u, v, centreU, centreV, radiusOf, source];
            continue;
          }
          const radius = valueOf(radiusOf);
          if (angle !== null) {
            if (!knowsU) place(u, valueOf(centreU) + radius * Math.cos(angle));
            if (!knowsV) place(v, valueOf(centreV) + radius * Math.sin(angle));
            placed = true;
            continue;
          }
          const [known, across, knownCentre, acrossCentre] = knowsU ? [u, v, centreU, centreV] : [v, u, centreV, centreU];
          const offset = valueOf(known) - valueOf(knownCentre);
          // False for a value that is not a number too: the line misses the circle.
          if (!(Math.abs(offset) <= radius + TOLERANCE)) return refusalOfIds('inconsistent', [source]);
          const root = Math.sqrt(Math.max(0, radius * radius - offset * offset));
          const saved = model.stored[across] - model.stored[acrossCentre];
          // Saved where the line touches the circle, the end has no side of the centre to go to once it cuts it.
          if (!(Math.abs(saved) > TOLERANCE) && root > TOLERANCE) return refusalOfIds('underdetermined', [source]);
          place(across, valueOf(acrossCentre) + Math.sign(saved) * root);
          placed = true;
        }
        if (!placed && waiting !== null) {
          // Revit was shown to put the end where a line that keeps its slope meets the circle. Where a label gives a side its slope,
          // the line an end is held on may turn with the label (the end on that side, or a fixed offset from a point of it), and
          // where it then meets the circle was not shown: no end is placed on a line.
          if (turning) return refusalOfIds('underdetermined', [waiting[6]]);
          const miss = placeOnLine(...waiting);
          if (miss !== null) return miss;
          placed = true;
        }
      }
      return null;
    };

    const all = model.equations.map((_, e) => e);
    for (const e of all) if (!model.equations[e].weak) hold(reduced(e));
    const strongMiss = placeArcEnds(false);
    if (strongMiss !== null) return strongMiss;
    const cloneRow = (row) => ({ coefficients: new Map(row.coefficients), right: row.right, exact: row.exact });
    const strongPivots = [...pivots].map(([key, row]) => [key, cloneRow(row)]);
    // Work-plane offsets yield to driving constraints, but precede unlocked dimensions. Peers must hold together.
    const yielding = new Set();
    const heldWeak = new Set();
    // The two segments of one unlocked dimension, a plane m hung between the references a and b. Revit was seen to let a plane between
    // two unlocked dimensions follow the side that moved, and to hold the first segment in the one dimension seen, where that is the
    // side that moves too: so the second yields only where the strong relations place a and b alone, a moves from where it was saved
    // and b does not, and nothing else places m. Any other case keeps its contradiction.
    const secondOfTwo = (e) => {
        const same = all.filter((x) => model.equations[x].source === model.equations[e].source);
        if (same.length !== 2 || same[1] !== e || !heldWeak.has(same[0])
            || !same.every((x) => model.equations[x].weak && !model.equations[x].workPlane && !model.equations[x].mustHold
                && model.equations[x].slope === undefined && model.equations[x].trig === undefined && model.equations[x].terms.length === 2)) return false;
        const [first, second] = [model.equations[same[0]].terms, model.equations[same[1]].terms];
        if (first[0][1] !== 1 || first[1][1] !== -1 || second[0][1] !== 1 || second[1][1] !== -1 || first[0][0] !== second[1][0]) return false;
        const [a, m, b] = [first[1][0], first[0][0], second[0][0]];
        if (a === m || b === m || a === b) return false;
        const strong = new Map(strongPivots);
        const alone = (variable) => model.anchored[variable] ? model.stored[variable]
            : strong.get(variable)?.coefficients.size === 1 ? strong.get(variable).right : null;
        // A place that is not a number is neither where it was saved nor away from it.
        const away = (variable) => alone(variable) === null ? null : Math.abs(alone(variable) - model.stored[variable]);
        return alone(m) === null && away(a) !== null && away(b) !== null && away(a) > TOLERANCE && away(b) <= TOLERANCE;
    };
    const disagreeing = [];
    // The variables whose place depends on which weak relation is let go (FamilySolution.Unsettled).
    const unsettled = new Set();
    for (const workPlane of [true, false]) {
        const group = all.filter((e) => model.equations[e].weak && !model.equations[e].level && !!model.equations[e].workPlane === workPlane);
        for (const e of group) if (reduced(e).coefficients.size === 0) yielding.add(e);
        for (const e of group) {
          if (yielding.has(e)) continue;
          const row = reduced(e);
          if (row.coefficients.size === 0 && !workPlane && !model.equations[e].mustHold && secondOfTwo(e)) yielding.add(e);
          else if (row.coefficients.size === 0 && !(Math.abs(row.right) <= TOLERANCE)) disagreeing.push(e);
          else {
            if (row.coefficients.size > 0) heldWeak.add(e);
            hold(row);
          }
        }
    }
    // The wish of a free line to stay level, which Revit was seen to give up where the other relations turn the line: it comes after
    // every other weak relation (see the C# solver).
    // Where an instance may be stretched too, a wish that the others contradict is a disagreement as well (see the C# solver).
    const levels = all.filter((e) => model.equations[e].weak && model.equations[e].level);
    const stretches = model.placements.some((placement) => placement.flex !== undefined);
    for (const e of levels) {
        if (reduced(e).coefficients.size !== 0) continue;
        if (stretches &&!(Math.abs(reduced(e).right) <= TOLERANCE)) disagreeing.push(e);
        else yielding.add(e);
    }
    for (const e of levels.filter((x) => !yielding.has(x) && !disagreeing.includes(x))) {
        const row = reduced(e);
        if (row.coefficients.size === 0 && !(Math.abs(row.right) <= TOLERANCE)) disagreeing.push(e);
        else {
            if (row.coefficients.size > 0) heldWeak.add(e);
            hold(row);
        }
    }
    // A weak relation the held ones contradict is no relation the type needs where it does not matter which of the weak ones is
    // let go: every place a form, an instance, an arc end or a group that stays reads is the same in each choice.
    // The ends of arcs are placed after the weak relations are held and may satisfy them then: with arcs the check of the
    // equations below tells.
    if (disagreeing.length > 0 && arcEnds.length === 0) {
      if (disagreeing.length > 1) return refusalOfIds('inconsistent', disagreeing.map((e) => model.equations[e].source));
      const used = new Set(model.asked ?? []);
      for (const extrusion of model.extrusions) usedByExtrusion(extrusion).forEach((variable) => used.add(variable));
      for (const revolution of model.revolutions) usedByRevolution(revolution).forEach((variable) => used.add(variable));
      for (const sweep of model.sweeps) usedBySweep(sweep).forEach((variable) => used.add(variable));
      for (const variable of usedByKept(model)) used.add(variable);
      for (const placement of model.placements) [...placement.origin, ...(placement.turn?.fixed ?? []), ...(placement.turn?.frame ?? []), ...(placement.turn?.lineStart ?? []), ...(placement.flex ? [placement.flex.variable] : [])].forEach((variable) => used.add(variable));
      for (const end of arcEnds) [...end.slice(0, 5), ...(end[7] ? [end[7][0]] : [])].forEach((variable) => used.add(variable));
      // The groups that stay, verified or not, and what C# alone reads (FamilySolver.UsedUnseen).
      for (const variable of model.used ?? []) used.add(variable);
      for (const [terms] of model.guides ?? []) for (const [variable] of terms) used.add(variable);
      // The place of every variable when the rows held are all there is: a pivot is what its row says of the free ones.
      const settle = () => {
        const settled = model.stored.slice();
        for (const [pivot, row] of pivots) {
          let sum = 0;
          for (const [variable, value] of row.coefficients) if (variable !== pivot) sum += numberOf(value) * model.stored[variable];
          settled[pivot] = row.right - sum;
        }
        return settled;
      };
      const base = settle();
      const kept = [...pivots].map(([key, row]) => [key, cloneRow(row)]);
      const weak = all.filter((e) => model.equations[e].weak && !yielding.has(e));
      let same = true;
      for (const last of weak) {
        pivots.clear();
        for (const [key, row] of strongPivots) pivots.set(key, cloneRow(row));
        for (const e of [...weak.filter((other) => other !== last), last]) hold(reduced(e));
        const elsewhere = settle();
        for (const [variable, place] of elsewhere.entries()) {
          if (Math.abs(place - base[variable]) <= TOLERANCE) continue;
          unsettled.add(variable);
          if (used.has(variable)) same = false;
        }
      }
      pivots.clear();
      for (const [key, row] of kept) pivots.set(key, row);
      if (!same) return refusalOfIds('inconsistent', [model.equations[disagreeing[0]].source]);
      for (const e of disagreeing) yielding.add(e);
    }
    const weakMiss = placeArcEnds(true);
    if (weakMiss !== null) return weakMiss;
    // The slope a side takes is that of places the relations have found by now, which is no linear relation.
    for (const [u0, v0, u1, v1, u2, v2, u3, v3, offset, source] of model.parallels ?? []) {
      if (![u0, v0, u1, v1, u2, u3].every(determined)) continue;
      const run = valueOf(u1) - valueOf(u0);
      // A side that stands upright or turns over puts the other one on a side of it that was not seen.
      if (!(run * Math.sign(model.stored[u1] - model.stored[u0]) > TOLERANCE)) return refusalOfIds('inconsistent', [source]);
      const slope = run === 0 ? 0 : (valueOf(v1) - valueOf(v0)) / run;
      for (const [along, across] of [[u2, v2], [u3, v3]])
        place(across, valueOf(v0) + slope * (valueOf(along) - valueOf(u0)) + offset * Math.sqrt(1 + slope * slope));
    }
    const undetermined = [
      ...model.extrusions.filter((extrusion) => !usedByExtrusion(extrusion).every(determined)),
      ...model.revolutions.filter((revolution) => !usedByRevolution(revolution).every(determined)),
      ...model.sweeps.filter((sweep) => !usedBySweep(sweep).every(determined)),
      ...(model.kept ?? []).filter((form) => !form.variables.every(determined)),
      ...model.placements.filter((placement) => !placement.origin.every(determined) || (placement.flex !== undefined && !determined(placement.flex.variable))),
      ...(model.combinations ?? []).filter((form) => !paintPlaces(form).every(determined)),
    ].map((item) => item.id)
      // The variables a loaded family that cuts what it stands on has to determine for its voids.
      .concat((model.asked ?? []).filter((variable) => !determined(variable)));
    // Revit moves an element only when a relation is broken: a variable the relations do not place stays where it is stored when
    // every relation holds with it there (FamilySolver.HoldsWhereStored), and the type asks nothing of it.
    const holdsWhereStored = () => {
      const at = model.stored.map((stored, variable) => (determined(variable) ? valueOf(variable) : stored));
      const unmoved = (variable) => Math.abs(at[variable] - model.stored[variable]) <= ROUNDING;
      // What Revit does with a semi-axis the relations leave free was not shown (see KeepLooseEllipses). A family with a form kept
      // as stored is the exception: there an ellipse none of whose places moved also stays.
      const ellipses = [
        ...model.extrusions.flatMap((extrusion) => [...(extrusion.arcs ?? []), ...(extrusion.blend?.arcs ?? [])]),
        ...model.revolutions.flatMap((revolution) => revolution.arcs ?? []),
        ...model.sweeps.flatMap((sweep) => sweep.arcs ?? []),
      ].flat().filter((arc) => arc !== null && arc.length > 7);
      const kept = (model.kept ?? []).length > 0;
      if (!ellipses.every((arc) => {
        const places = [arc[0], arc[1], arc[2], arc[7]];
        return places.every(determined) || (kept && places.every(unmoved));
      })) return false;
      // A form with a place no relation gives stays whole as stored or is placed whole by the relations (FamilySolver.HoldsWhereStored).
      const whole = (used) => used.every(determined) || used.every(unmoved);
      if (!model.extrusions.every((extrusion) => whole(usedByExtrusion(extrusion)))
        || !model.revolutions.every((revolution) => whole(usedByRevolution(revolution)))
        || !model.sweeps.every((sweep) => whole(usedBySweep(sweep)))
        || !(model.combinations ?? []).every((form) => paintPlaces(form).every(determined))
        || !(model.kept ?? []).every((form) => whole(form.variables))) return false;
      // Where an instance of a loaded family stands with a free place, the host that moves it was not shown.
      if (!model.placements.every((placement) => placement.origin.every(determined)
        && (placement.flex === undefined || determined(placement.flex.variable)))) return false;
      return all.every((e) => {
        // A relation that yielded with a free place in it was not met in the saved state, nor does it say where the place goes.
        if (yielding.has(e) && !model.equations[e].mustHold && model.equations[e].terms.every(([variable]) => determined(variable))) return true;
        let sum = 0;
        for (const [index, [variable, coefficient]] of model.equations[e].terms.entries()) sum += weighed(e, index, coefficient) * at[variable];
        return Math.abs(sum - targets[e]) <= TOLERANCE;
      }) && arcEnds.every(([u, v, centreU, centreV, radiusOf, ownAngle, , span]) => {
        const angle = span !== undefined ? span[1] + span[2] * at[span[0]] : ownAngle;
        const du = at[u] - at[centreU];
        const dv = at[v] - at[centreV];
        const own = [u, v, centreU, centreV, radiusOf];
        // The circle of an arc is no linear relation: an end the relations leave a coordinate of stays only on a circle that is as
        // stored, whole.
        const untouched = () => [...own, span !== undefined ? span[0] : u].every((variable) => Math.abs(at[variable] - model.stored[variable]) <= ROUNDING);
        return (angle !== null
          ? Math.abs(du - at[radiusOf] * Math.cos(angle)) <= TOLERANCE && Math.abs(dv - at[radiusOf] * Math.sin(angle)) <= TOLERANCE
          : Math.abs(Math.sqrt(du * du + dv * dv) - at[radiusOf]) <= TOLERANCE) && (own.every(determined) || untouched());
      });
    };
    if (undetermined.length > 0 && !(keepStored && holdsWhereStored())) return refusalOfIds('underdetermined', undetermined);

    const positions = model.stored.slice();
    const radii = [];
    for (const radius of new Set(arcEnds.filter((end) => end[5] !== null).map((end) => end[4]))) {
      if (determined(radius)) continue;
      const row = reduce({ coefficients: new Map([[radius, fractionOf(-1)]]), right: 0 });
      for (const [key, value] of row.coefficients) row.right -= numberOf(value) * positions[key];
      radii.push(row);
    }
    if (radii.some((row) => row.right <= TOLERANCE)) {
      // Fitting a radius moves free places, which are to stay where they are stored.
      if (undetermined.length > 0) return refusalOfIds('underdetermined', undetermined);
      fitRadii(radii, positions);
    }
    for (const [pivot, row] of pivots) {
      let sum = 0;
      for (const [variable, value] of row.coefficients) if (variable !== pivot) sum += numberOf(value) * positions[variable];
      positions[pivot] = row.right - sum;
    }
    const broken = all.filter((e) => {
      if (yielding.has(e) && !model.equations[e].mustHold) return false;
      let sum = 0;
      for (const [index, [variable, coefficient]] of model.equations[e].terms.entries()) {
        sum += weighed(e, index, coefficient) * positions[variable];
      }
      return !(Math.abs(sum - targets[e]) <= TOLERANCE);
    }).map((e) => model.equations[e].source);
    // Two places a relation reads one from the other may not be one.
    for (const [first, second, source] of model.apart ?? []) {
      if (!(Math.abs(positions[first] - positions[second]) > TOLERANCE)) broken.push(source);
    }
    // Another thickness or an arc may have placed the side already: it must still run beside its leader (FamilySolver.Beside).
    for (const [u0, v0, u1, v1, u2, v2, u3, v3, offset, source] of model.parallels ?? []) {
      const run = positions[u1] - positions[u0];
      const rise = positions[v1] - positions[v0];
      if (![[u2, v2], [u3, v3]].every(([along, across]) => Math.abs((run * (positions[across] - positions[v0])
        - rise * (positions[along] - positions[u0])) / Math.sqrt(run * run + rise * rise) - offset * Math.sign(run)) <= TOLERANCE)) broken.push(source);
    }
    // An end the relations place must be on its circle, and at its angle when the sketch holds it there.
    for (const [u, v, centreU, centreV, radiusOf, ownAngle, source, span] of arcEnds) {
      // At an angle the radius is above zero: below it the end is on the other side of the centre, placed or not.
      if ((ownAngle !== null || span !== undefined) && !(positions[radiusOf] > TOLERANCE)) broken.push(source);
      // A span must be positive; the profile checks whether its ends are too close. It stays on the side of half a turn that the
      // saved one is on, as the arc keeps the side its ends are drawn on; at half a turn nothing shows that side.
      if (span !== undefined && !spanKept(model.stored[span[0]], positions[span[0]])) broken.push(source);
      if (![u, v, centreU, centreV, radiusOf].every(determined)) continue;
      const angle = span !== undefined ? span[1] + span[2] * positions[span[0]] : ownAngle;
      const du = positions[u] - positions[centreU];
      const dv = positions[v] - positions[centreV];
      const radius = positions[radiusOf];
      const on = angle !== null
        ? Math.abs(du - radius * Math.cos(angle)) <= TOLERANCE && Math.abs(dv - radius * Math.sin(angle)) <= TOLERANCE
        : Math.abs(Math.sqrt(du * du + dv * dv) - radius) <= TOLERANCE;
      if (!on) broken.push(source);
    }
    if (broken.length > 0) return refusalOfIds('inconsistent', broken);
    // A group no element of a checked kind holds may not move: where it goes would depend on which element Revit holds.
    for (const [variables, element] of model.stays ?? []) {
      if (variables.some((variable) => !(Math.abs(positions[variable] - model.stored[variable]) <= TOLERANCE))) {
        return refusalOfIds('unverified-anchor', [element]);
      }
    }
    if (!guides) return { positions, unsettled };
    // A guide may move only what the relations leave free and nothing else depends on: what they tie to an arc or to a group that
    // stays stands where it was chosen (FamilySolver.UnmetGuide). The guides must then hold together for some place of the rest.
    // A place a form uses that the relations leave free stays where it is stored: no guide may be met by moving it.
    const kept = undetermined.length === 0 ? [] : [
      ...model.extrusions.flatMap(usedByExtrusion), ...model.revolutions.flatMap(usedByRevolution), ...model.sweeps.flatMap(usedBySweep),
      ...usedByKept(model),
      ...model.placements.flatMap((placement) => [...placement.origin, ...(placement.flex !== undefined ? [placement.flex.variable] : [])]),
      ...(model.asked ?? []),
    ].filter((variable) => !determined(variable));
    const chosen = new Set([...(model.guideHeld ?? []), ...kept, ...arcEnds.flatMap((end) => [...end.slice(0, 5), ...(end[7] ? [end[7][0]] : [])])]);
    for (let count = -1; count !== chosen.size;) {
      count = chosen.size;
      for (const row of pivots.values()) {
        const keys = [...row.coefficients.keys()];
        if (keys.some((key) => chosen.has(key))) keys.forEach((key) => chosen.add(key));
      }
    }
    for (const [terms, constant, source] of model.guides) {
      const row = { coefficients: new Map(), right: constant };
      for (const [variable, coefficient] of terms) {
        if (model.anchored[variable] || chosen.has(variable)) row.right -= coefficient * positions[variable];
        else addTo(row, variable, fractionOf(coefficient));
      }
      reduce(row);
      if (row.coefficients.size === 0 && !(Math.abs(row.right) <= TOLERANCE)) return refusalOfIds('inconsistent', [source]);
      hold(row);
    }
    return { positions, unsettled };
  };

  // ---- The profiles (FamilyContourChecks). A point of a profile is [u, v].

  // The angle and the cosine and sine as FamilyContourChecks.Atan2 and CosSin compute them: the library functions of the page
  // and of .NET differ in the last bit, which a polygon cut along an angle triangulates differently.
  const atan2 = (y, x) => {
    const ax = Math.abs(x), ay = Math.abs(y);
    if (ax === 0 && ay === 0) return 0;
    let t = Math.min(ax, ay) / Math.max(ax, ay);
    for (let i = 0; i < 3; i++) t /= 1 + Math.sqrt(1 + t * t);
    const t2 = t * t;
    let angle = 8 * t * (1 + t2 * (-1.0 / 3 + t2 * (1.0 / 5 + t2 * (-1.0 / 7 + t2 * (1.0 / 9 + t2 * (-1.0 / 11 + t2 * (1.0 / 13 + t2 * (-1.0 / 15))))))));
    if (ay > ax) angle = Math.PI / 2 - angle;
    if (x < 0) angle = Math.PI - angle;
    return y < 0 ? -angle : angle;
  };
  const cosSin = (x) => {
    const k = Math.floor(x * 0.6366197723675814 + 0.5);
    const r = ((x - k * 1.57079632673412561417e+00) - k * 6.07710050630396597660e-11) - k * 2.02226624871116645580e-21;
    const r2 = r * r;
    const sin = r * (1 + r2 * (-1.0 / 6 + r2 * (1.0 / 120 + r2 * (-1.0 / 5040 + r2 * (1.0 / 362880 + r2 * (-1.0 / 39916800 + r2 * (1.0 / 6227020800 + r2 * (-1.0 / 1307674368000 + r2 * (1.0 / 355687428096000)))))))));
    const cos = 1 + r2 * (-0.5 + r2 * (1.0 / 24 + r2 * (-1.0 / 720 + r2 * (1.0 / 40320 + r2 * (-1.0 / 3628800 + r2 * (1.0 / 479001600 + r2 * (-1.0 / 87178291200 + r2 * (1.0 / 20922789888000))))))));
    switch (((k % 4) + 4) % 4) {
      case 0: return [cos, sin];
      case 1: return [-sin, cos];
      case 2: return [-cos, -sin];
      default: return [sin, -cos];
    }
  };

  // The points between the ends of an arc, in the order it is run, where it is cut into its facets. An arc of no whole quarters
  // (quarters 0) runs from the corner `start` to the corner `end`.
  // A part of an ellipse has an eighth item, its semi-axis along v, the radius being that along u; it is of whole quarters.
  const between = (arc, positions, facetsPerTurn, start, end) => {
    const [centreU, centreV, radius, way, startQuarter, quarters, stored] = arc;
    const cu = positions[centreU];
    const cv = positions[centreV];
    const r = positions[radius];
    const rv = arc.length > 7 ? positions[arc[7]] : r;
    const points = [];
    if (quarters === 0) {
      const first = atan2(start[1] - cv, start[0] - cu);
      let turn = way * (atan2(end[1] - cv, end[0] - cu) - first);
      turn -= 2 * Math.PI * Math.floor(turn / (2 * Math.PI));
      const cut = facetsPerTurn > 0 ? Math.max(stored, Math.ceil(turn / (2 * Math.PI) * facetsPerTurn)) : stored;
      for (let facet = 1; facet < cut; facet++) {
        const angle = first + way * turn * facet / cut;
        const [cos, sin] = cosSin(angle);
        points.push([cu + r * cos, cv + r * sin]);
      }
      return points;
    }
    const facets = facetsPerTurn > 0 ? Math.max(stored, Math.ceil(quarters * facetsPerTurn / 4)) : stored;
    for (let facet = 1; facet < facets; facet++) {
      // The ends lie on the axes through the centre, so the direction of the start is a multiple of a quarter turn.
      const angle = Math.PI / 2 * (startQuarter + way * quarters * facet / facets);
      const [cos, sin] = cosSin(angle);
      points.push([cu + r * cos, cv + rv * sin]);
    }
    return points;
  };

  // The loops of a profile in the two axes that follow `axis`, the normal of its plane.
  const outlines = ({ loops, arcs }, axis, positions, facetsPerTurn) => {
    const u = (axis + 1) % 3;
    const v = (axis + 2) % 3;
    return loops.map((loop, l) => {
      const points = [];
      const segments = [];
      const corner = (i) => [positions[loop[i][u]], positions[loop[i][v]]];
      for (let i = 0; i < loop.length; i++) {
        points.push(corner(i));
        segments.push(i);
        const arc = arcs === null ? null : arcs[l][i];
        if (arc === null) continue;
        for (const point of between(arc, positions, facetsPerTurn, corner(i), corner((i + 1) % loop.length))) {
          points.push(point);
          segments.push(i);
        }
      }
      return { points, segments };
    });
  };

  const contains = (loop, point) => {
    let inside = false;
    for (let i = 0; i < loop.length; i++) {
      const a = loop[i];
      const b = loop[(i + 1) % loop.length];
      if ((a[1] > point[1]) !== (b[1] > point[1]) && point[0] < a[0] + (point[1] - a[1]) / (b[1] - a[1]) * (b[0] - a[0])) {
        inside = !inside;
      }
    }
    return inside;
  };
  // nesting[i][j] is true when loop j lies inside loop i; the loops do not meet each other.
  const nesting = (loops) => loops.map((outer, i) => loops.map((inner, j) => i !== j && contains(outer, inner[0])));
  const sameNesting = (a, b) => {
    const first = nesting(a).flat();
    const second = nesting(b).flat();
    return first.length === second.length && first.every((value, i) => value === second[i]);
  };

  // From a point to the segment a-b, which has a length.
  const distance = (point, a, b) => {
    const du = b[0] - a[0];
    const dv = b[1] - a[1];
    const along = Math.min(Math.max(((point[0] - a[0]) * du + (point[1] - a[1]) * dv) / (du * du + dv * dv), 0), 1);
    const x = point[0] - a[0] - along * du;
    const y = point[1] - a[1] - along * dv;
    return Math.sqrt(x * x + y * y);
  };
  const cross = (a, b, point) => (b[0] - a[0]) * (point[1] - a[1]) - (b[1] - a[1]) * (point[0] - a[0]);

  // Every segment keeps a length and its direction, and consecutive segments of a loop do not run back along each other;
  // `apart` says whether two other segments meet.
  const segmentsHold = (loops, saved, apart) => {
    const segments = [];
    for (let l = 0; l < loops.length; l++) {
      const count = loops[l].length;
      for (let i = 0; i < count; i++) {
        const a = loops[l][i];
        const b = loops[l][(i + 1) % count];
        const du = b[0] - a[0];
        const dv = b[1] - a[1];
        const savedA = saved[l][i];
        const savedB = saved[l][(i + 1) % count];
        // Both comparisons are false for a position that is not a number.
        if (!(Math.sqrt(du * du + dv * dv) > TOLERANCE && du * (savedB[0] - savedA[0]) + dv * (savedB[1] - savedA[1]) > 0)) {
          return false;
        }
        segments.push({ loop: l, index: i, a, b });
      }
    }
    for (let first = 0; first < segments.length; first++) {
      for (let second = first + 1; second < segments.length; second++) {
        const s = segments[first];
        const t = segments[second];
        const follows = s.loop === t.loop && (s.index + 1) % loops[s.loop].length === t.index;
        const precedes = s.loop === t.loop && (t.index + 1) % loops[s.loop].length === s.index;
        if (follows || precedes) {
          // They share a corner; neither may run back along the other.
          const before = follows ? s : t;
          const after = follows ? t : s;
          if (distance(before.a, after.a, after.b) <= TOLERANCE || distance(after.b, before.a, before.b) <= TOLERANCE) return false;
        } else if (apart(s, t)) return false;
      }
    }
    return true;
  };

  // A radius that is not above zero is no arc.
  const radiiHold = (arcs, positions) => (arcs ?? []).every((loop) =>
    loop.every((arc) => arc === null || [arc[2], ...arc.slice(7)].every((radius) =>
      positions[radius] > TOLERANCE && Number.isFinite(positions[radius]))));

  // Whether the outlines of a profile keep what those of its stored positions have.
  const outlinesHold = (loops, saved) => loops.every((loop) => loop.length >= 3)
    && segmentsHold(loops, saved, (s, t) =>
      (cross(s.a, s.b, t.a) * cross(s.a, s.b, t.b) < 0 && cross(t.a, t.b, s.a) * cross(t.a, t.b, s.b) < 0)
      || distance(s.a, t.a, t.b) <= TOLERANCE || distance(s.b, t.a, t.b) <= TOLERANCE
      || distance(t.a, s.a, s.b) <= TOLERANCE || distance(t.b, s.a, s.b) <= TOLERANCE)
    && sameNesting(loops, saved);

  const extrusionHolds = (extrusion, positions, stored) => {
    const height = positions[extrusion.end] - positions[extrusion.start];
    // A blend may be drawn from the higher profile to the lower one.
    if (!((extrusion.blend ? Math.abs(height) : height) > TOLERANCE && Number.isFinite(height)) || !radiiHold(extrusion.arcs, positions)) return false;
    // Which cap the file stores looking into the solid is known only for the way the saved type draws it.
    if (extrusion.blend && (extrusion.blend.startInward || extrusion.blend.endInward)
      && !(height * (stored[extrusion.end] - stored[extrusion.start]) > 0)) return false;
    // The profile at the end of a blend holds as the one at the start does, and so keeps the way it turns.
    const blend = extrusion.blend ?? null;
    if (blend !== null && !radiiHold(blend.arcs, positions)) return false;
    const holds = (profile) => outlinesHold(outlines(profile, extrusion.axis, positions, 0).map((outline) => outline.points),
      outlines(profile, extrusion.axis, stored, 0).map((outline) => outline.points));
    return holds(extrusion) && (blend === null || holds(blend));
  };

  // ---- Revolutions (FamilyRevolutionBuilder). A corner of a profile is [distance from the axis, position along it].

  // A revolution about a leaning axis as one about an axis along revolution.axis (FamilyRevolutionBuilder.Flatten): every corner and
  // arc centre is turned about the point of the axis by the lean into new positions after those given, with the axis at 0.
  const flattenRevolution = (revolution, positions) => {
    const lean = revolution.lean ?? 0;
    if (!lean) return [revolution, positions];
    const { axis, normal } = revolution;
    const across = 3 - axis - normal;
    const [cos, sin] = cosSin(lean);
    const u0 = positions[revolution.axisPosition];
    const v0 = positions[revolution.axisAlong];
    const turned = Array.from(positions);
    const add = (value) => turned.push(value) - 1;
    const turn = (u, v) => [add((u - u0) * cos - (v - v0) * sin), add((u - u0) * sin + (v - v0) * cos)];
    const corner = (vertex) => {
      const [d, s] = turn(positions[vertex[across]], positions[vertex[axis]]);
      const nodes = vertex.slice();
      nodes[across] = d;
      nodes[axis] = s;
      return nodes;
    };
    const first = (normal + 1) % 3;
    const arc = (segment) => {
      if (segment === null) return null;
      const [cu, cv] = [positions[segment[0]], positions[segment[1]]];
      const [d, s] = first === across ? turn(cu, cv) : turn(cv, cu);
      const moved = segment.slice();
      [moved[0], moved[1]] = first === across ? [d, s] : [s, d];
      return moved;
    };
    const flat = {
      ...revolution,
      loops: revolution.loops.map((loop) => loop.map(corner)),
      arcs: revolution.arcs === null ? null : revolution.arcs.map((loop) => loop.map(arc)),
      axisPosition: add(0),
      lean: 0,
      axisAlong: undefined,
    };
    return [flat, turned];
  };
  // The faces of the flat form of a leaning revolution, turned back into the frame of the family (FamilyRevolutionBuilder.CarryFaces).
  const carriedBack = (revolution, positions, faces) => {
    const { axis, normal } = revolution;
    const across = 3 - axis - normal;
    const [cos, sin] = cosSin(revolution.lean);
    const u0 = positions[revolution.axisPosition];
    const v0 = positions[revolution.axisAlong];
    const carry = (point, place) => {
      const result = point.slice();
      const [du, dv] = place ? [u0, v0] : [0, 0];
      result[across] = du + point[across] * cos + point[axis] * sin;
      result[axis] = dv - point[across] * sin + point[axis] * cos;
      return result;
    };
    return faces.map((face) => ({
      ...face,
      outer: face.outer.map((point) => carry(point, true)),
      inner: face.inner ? face.inner.map((hole) => hole.map((point) => carry(point, true))) : face.inner,
      normal: carry(face.normal, false),
    }));
  };

  const profiles = (revolution, positions) => {
    const across = 3 - revolution.axis - revolution.normal;
    const axis = positions[revolution.axisPosition];
    return revolution.loops.map((loop) => loop.map((corner) => [positions[corner[across]] - axis, positions[corner[revolution.axis]]]));
  };
  // The loops as `profiles`, with the points between the ends of the arcs; segments[p] is the curve of the loop whose
  // outline edge starts at point p.
  const profileOutlines = (revolution, positions, facetsPerTurn) => {
    const axis = positions[revolution.axisPosition];
    // An arc is in the two axes that follow the normal; one of them is across the axis of the turn, the other along it.
    const acrossFirst = 3 - revolution.axis - revolution.normal === (revolution.normal + 1) % 3;
    // A corner in the two axes that follow the normal, which the arcs are in.
    const inPlane = (corner) => [positions[corner[(revolution.normal + 1) % 3]], positions[corner[(revolution.normal + 2) % 3]]];
    return profiles(revolution, positions).map((loop, l) => {
      const points = [];
      const segments = [];
      const corners = revolution.loops[l];
      for (let i = 0; i < loop.length; i++) {
        points.push(loop[i]);
        segments.push(i);
        const arc = revolution.arcs === null ? null : revolution.arcs[l][i];
        if (arc === null) continue;
        for (const [u, v] of between(arc, positions, facetsPerTurn, inPlane(corners[i]), inPlane(corners[(i + 1) % loop.length]))) {
          points.push(acrossFirst ? [u - axis, v] : [v - axis, u]);
          segments.push(i);
        }
      }
      return { points, segments };
    });
  };
  // The sign of the side of the axis the profile stands on (the first corner off the axis); 0 when all lie on it.
  const sideOfAxis = (loops) => {
    for (const loop of loops) for (const corner of loop) if (Math.abs(corner[0]) > TOLERANCE) return Math.sign(corner[0]);
    return 0;
  };
  // The loops as seen from the side they stand on, to tell what lies inside what.
  const oneSide = (loops, side) => loops.map((loop) => loop.map((corner) => [corner[0] * side, corner[1]]));
  const areaOfProfile = (loop) => {
    let sum = 0;
    for (let i = 0; i < loop.length; i++) {
      sum += loop[i][0] * loop[(i + 1) % loop.length][1] - loop[(i + 1) % loop.length][0] * loop[i][1];
    }
    return sum / 2;
  };

  // Whether the segments a-b and c-d have a point in common.
  const meet = (a, b, c, d) => {
    const turnOf = (o, p, q) => (p[0] - o[0]) * (q[1] - o[1]) - (p[1] - o[1]) * (q[0] - o[0]);
    const d1 = turnOf(c, d, a);
    const d2 = turnOf(c, d, b);
    const d3 = turnOf(a, b, c);
    const d4 = turnOf(a, b, d);
    const scale = Math.max(1, Math.max(Math.abs(b[0] - a[0]) + Math.abs(b[1] - a[1]), Math.abs(d[0] - c[0]) + Math.abs(d[1] - c[1])));
    const eps = TOLERANCE * scale;
    const opposite = (x, y) => (x > eps && y < -eps) || (x < -eps && y > eps);
    if (opposite(d1, d2) && opposite(d3, d4)) return true;
    // A line that touches the other, or lies along it.
    const on = (s, e, p) => Math.abs(turnOf(s, e, p)) <= eps
      && p[0] >= Math.min(s[0], e[0]) - TOLERANCE && p[0] <= Math.max(s[0], e[0]) + TOLERANCE
      && p[1] >= Math.min(s[1], e[1]) - TOLERANCE && p[1] <= Math.max(s[1], e[1]) + TOLERANCE;
    return on(c, d, a) || on(c, d, b) || on(a, b, c) || on(a, b, d);
  };

  const revolutionHolds = (revolution, positions, stored) => {
    if (revolution.lean) return revolutionHolds(...flattenRevolution(revolution, positions), flattenRevolution(revolution, stored)[1]);
    if (!radiiHold(revolution.arcs, positions)) return false;
    // The curves of a corner no join makes end together.
    for (const [first, second] of revolution.gaps ?? []) {
      for (let axis = 0; axis < 3; axis++) {
        if (axis !== revolution.normal && !(Math.abs(positions[first[axis]] - positions[second[axis]]) <= TOLERANCE)) return false;
      }
    }
    const loops = profileOutlines(revolution, positions, 0).map((outline) => outline.points);
    const saved = profileOutlines(revolution, stored, 0).map((outline) => outline.points);
    if (![...loops, ...saved].every((loop) => loop.every((corner) => Number.isFinite(corner[0]) && Number.isFinite(corner[1])))) {
      return false;
    }
    // Loops on both sides of the axis would turn into solids that overlap.
    const side = sideOfAxis(loops);
    if (side === 0 || loops.some((loop) => loop.some((corner) => corner[0] * side < -TOLERANCE))) return false;
    if (loops.some((loop) => loop.length < 3 || !(Math.abs(areaOfProfile(loop)) > TOLERANCE))) return false;
    return segmentsHold(loops, saved, (s, t) => meet(s.a, s.b, t.a, t.b)) && sameNesting(oneSide(loops, side), oneSide(saved, side));
  };

  // ---- Sweeps (FamilySweepBuilder). A point of a profile is [a, b]: to the side of the path, and along the normal of the
  // plane of the path.

  // The axis square to a segment of a path in the plane of the path, and the way along it that a goes.
  const sideOfStep = (normal, [axis, way]) => [3 - normal - axis, axis === (normal + 1) % 3 ? way : -way];

  // A leg of a path that runs along no axis of its plane (FamilySweep.Slants): [[from, to], heldStart, heldEnd], the two points of
  // the line it lies on and the axis whose coordinate holds each of its corners; null for a leg along an axis, and for every leg
  // of data that has none.
  // A leg no arc rounds (an own leg) has a fourth entry, true: its line is the one through its own corners.
  const slantOf = (sweep, segment) => {
    const slants = sweep.slants ?? [];
    if (sweep.closed && slants.length > 0) segment = (segment % slants.length + slants.length) % slants.length;
    return segment >= 0 && segment < slants.length ? slants[segment] ?? null : null;
  };

  // A leg that starts at a corner and runs tangent to the circle of the arc that rounds its end has a fifth entry,
  // [[x, y, z] of the centre, radius, side] (FamilySlantTangent); its `to` point is the same as `from`, and unused.

  // Whether the leg a slant stands for is no leg along no axis (null), or one that may meet its neighbour at a mitre: one no arc
  // rounds, or one tangent to an arc at its end that starts at the mitre.
  const isOwn = (slant) => slant === null || slant[3] === true || slant.length > 4;

  // The two points of the line a slanted leg lies on (FamilySweepBuilder.LineOf). For a leg tangent to a circle the second is the
  // point where the tangent from the corner it starts at touches the circle, on the side the file draws it: not a number where
  // the corner is not outside the circle.
  const slantLine = (sweep, positions, slant) => {
    const [from, to] = slant[0].map((end) => end.map((variable) => positions[variable]));
    if (slant.length < 5) return [from, to];
    const [centreVariables, radiusVariable, side] = slant[4];
    const centre = centreVariables.map((variable) => positions[variable]);
    const radius = positions[radiusVariable];
    const u = (sweep.normal + 1) % 3;
    const v = (sweep.normal + 2) % 3;
    const wu = from[u] - centre[u];
    const wv = from[v] - centre[v];
    const far = wu * wu + wv * wv;
    const reach = far - radius * radius;
    const root = reach > TOLERANCE ? Math.sqrt(reach) : NaN;
    const point = from.slice();
    point[u] = centre[u] + radius * radius / far * wu - side * radius * root / far * wv;
    point[v] = centre[v] + radius * radius / far * wv + side * radius * root / far * wu;
    return [from, point];
  };

  // Whether a corner of an open path has a leg next to it that runs along no axis.
  const leansAt = (sweep, corner) => slantOf(sweep, corner - 1) !== null || slantOf(sweep, corner) !== null;

  const dotOf = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

  // A corner of the path (FamilySweepBuilder.Corner). Where a leg along no axis starts or stops, one coordinate is the variable of
  // the corner and the other is where the line of the leg is at it.
  const sweepCorner = (sweep, positions, corner) => {
    // The last leg of a closed path ends at its first corner.
    const at = sweep.path[sweep.closed ? (corner % sweep.path.length + sweep.path.length) % sweep.path.length : corner]
      .map((variable) => positions[variable]);
    if ((sweep.slants ?? []).length === 0) return at;
    const starting = slantOf(sweep, corner);
    const ending = slantOf(sweep, corner - 1);
    const slant = starting ?? ending;
    if (slant === null) return at;
    const held = starting !== null ? slant[1] : slant[2];
    // The end of a leg a label turns has both its coordinates.
    if (held < 0) return at;
    const free = 3 - sweep.normal - held;
    const [from, to] = slantLine(sweep, positions, slant);
    at[free] = from[free] + (at[held] - from[held]) * (to[free] - from[free]) / (to[held] - from[held]);
    return at;
  };

  // Where the profile stands across the leg it is drawn on: the corner of the path there, or where the leg starts for a profile turned
  // across a leg that an arc rounds (profileAt).
  const sweepProfileAcross = (sweep, positions, across) =>
    (sweep.profileAt ?? -1) >= 0 ? positions[sweep.profileAt] : sweepCorner(sweep, positions, sweep.on)[across];

  // The unit vector a leg of the path runs along.
  const sweepRun = (sweep, positions, segment) => {
    const count = sweep.steps.length;
    segment = (segment % count + count) % count;
    const run = [0, 0, 0];
    if (slantOf(sweep, segment) === null) {
      run[sweep.steps[segment][0]] = sweep.steps[segment][1];
      return run;
    }
    const from = sweepCorner(sweep, positions, segment);
    const to = sweepCorner(sweep, positions, segment + 1);
    for (let axis = 0; axis < 3; axis++) run[axis] = axis === sweep.normal ? 0 : to[axis] - from[axis];
    const length = Math.sqrt(run[0] * run[0] + run[1] * run[1] + run[2] * run[2]);
    return run.map((component) => component / length);
  };

  // The unit vector across a leg in the plane of the path, to the side that a of the profile goes to.
  const sweepSide = (sweep, positions, segment) => {
    const count = sweep.steps.length;
    segment = (segment % count + count) % count;
    const side = [0, 0, 0];
    if (slantOf(sweep, segment) === null) {
      const [axis, way] = sideOfStep(sweep.normal, sweep.steps[segment]);
      side[axis] = way;
      return side;
    }
    const up = [0, 0, 0];
    up[sweep.normal] = 1;
    return vectorCross(up, sweepRun(sweep, positions, segment));
  };

  // How far short of the corner of two legs an arc that rounds it starts and stops (FamilySweepBuilder.Setback).
  const sweepSetback = (sweep, positions, corner) => {
    const bends = sweep.bends ?? [];
    if (bends.length === 0 || bends[corner] < 0) return 0;
    const radius = positions[bends[corner]];
    if (!leansAt(sweep, corner)) return radius;
    const first = sweepRun(sweep, positions, corner - 1);
    const second = sweepRun(sweep, positions, corner);
    const dot = dotOf(first, second);
    const cross = vectorCross(first, second);
    return radius * Math.sqrt(cross[0] * cross[0] + cross[1] * cross[1] + cross[2] * cross[2]) / (1 + dot);
  };

  // Whether the legs along no axis are still what the model made them for these positions (FamilySweepBuilder.SlantsHold).
  const slantsHold = (sweep, positions, stored) => {
    const count = sweep.steps.length;
    const bends = sweep.bends ?? [];
    if (sweep.turn || (sweep.slants ?? []).length !== count) return false;
    // Where a leg that leans is not rounded by an arc it meets its neighbour at a mitre, which only an own leg may.
    for (let corner = sweep.closed ? 0 : 1; corner < count; corner++) {
      const before = slantOf(sweep, corner - 1);
      const after = slantOf(sweep, corner);
      if (leansAt(sweep, corner) && (bends.length === 0 || bends[corner] < 0) && !(isOwn(before) && isOwn(after))) return false;
    }
    for (let segment = 0; segment < count; segment++) {
      const slant = slantOf(sweep, segment);
      if (slant === null) continue;
      const [from, to] = slantLine(sweep, positions, slant);
      for (const held of [slant[1], slant[2]]) if (held >= 0 && !(Math.abs(to[held] - from[held]) > TOLERANCE)) return false;
      const run = sweepRun(sweep, positions, segment);
      if (!run.every(Number.isFinite) || !(sweepLength(sweep, stored, segment) > TOLERANCE)) return false;
      // Two point-held ends give a labelled leg its direction, even outside the saved half-plane.
      if (!(slant[3] === true && slant[1] === -1 && slant[2] === -1) && !(dotOf(run, sweepRun(sweep, stored, segment)) > TOLERANCE)) return false;
    }
    for (let corner = sweep.closed ? 0 : 1; corner < count; corner++) {
      if (!leansAt(sweep, corner)) continue;
      const first = sweepRun(sweep, positions, corner - 1);
      const second = sweepRun(sweep, positions, corner);
      const was = vectorCross(sweepRun(sweep, stored, corner - 1), sweepRun(sweep, stored, corner))[sweep.normal];
      const now = vectorCross(first, second)[sweep.normal];
      // The same way round as saved, and short of a half turn and of none.
      if (!(Math.abs(now) > TOLERANCE && Math.sign(now) === Math.sign(was) && 1 + dotOf(first, second) > TOLERANCE)) return false;
    }
    return true;
  };

  const sweepProfile = (sweep, positions, facetsPerTurn) => {
    const along = sweep.steps[sweep.on][0];
    const across = 3 - sweep.normal - along;
    const sideFirst = (along + 1) % 3 === across;
    const way = sideOfStep(sweep.normal, sweep.steps[sweep.on])[1];
    const origin = sweepProfileAcross(sweep, positions, across);
    return outlines(sweep, along, positions, facetsPerTurn).map(({ points, segments }) => ({
      points: points.map(([u, v]) => (sideFirst ? [way * (u - origin), v] : [way * (v - origin), u])),
      segments,
    }));
  };

  // The points where the arcs of no whole quarters of the profile go furthest along an axis, between their ends, as sweepProfile
  // gives its points.
  const sweepExtremes = (sweep, positions) => {
    if (sweep.arcs === null) return [];
    const along = sweep.steps[sweep.on][0];
    const across = 3 - sweep.normal - along;
    const sideFirst = (along + 1) % 3 === across;
    const way = sideOfStep(sweep.normal, sweep.steps[sweep.on])[1];
    const origin = sweepProfileAcross(sweep, positions, across);
    return sweep.loops.flatMap((loop, l) => loop.flatMap((corner, i) => {
      const arc = sweep.arcs[l][i];
      if (arc === null || arc[5] !== 0) return [];
      const [cu, cv, radius] = arc.slice(0, 3).map((variable) => positions[variable]);
      const angleOf = (at) => Math.atan2(positions[at[(along + 2) % 3]] - cv, positions[at[(along + 1) % 3]] - cu);
      const whole = (angle) => angle - 2 * Math.PI * Math.floor(angle / (2 * Math.PI));
      const start = angleOf(corner);
      const turn = whole(arc[3] * (angleOf(loop[(i + 1) % loop.length]) - start));
      return [[1, 0], [0, 1], [-1, 0], [0, -1]]
        .filter((_, quarter) => whole(arc[3] * (Math.PI / 2 * quarter - start)) <= turn)
        .map(([u, v]) => [cu + u * radius, cv + v * radius])
        .map(([u, v]) => (sideFirst ? [way * (u - origin), v] : [way * (v - origin), u]));
    }));
  };

  // The point of the profile at a corner of the path: as far to the side of each segment that meets there as the profile has
  // it, so that at a mitre it is on both.
  const sweepPoint = (sweep, positions, corner, [a, b]) => {
    const point = sweepCorner(sweep, positions, corner);
    point[sweep.normal] = b;
    const count = sweep.steps.length;
    const meeting = [corner - 1, corner].filter((segment) => sweep.closed || (segment >= 0 && segment < count));
    if (meeting.some((segment) => slantOf(sweep, segment) !== null)) {
      // A leg along no axis ends the path here, or meets the next at a mitre: the point is a from both, so it is on the sum of the
      // two sides over one more than the cosine between them (the sides turn as the legs do).
      if (meeting.length === 2 && meeting.every((segment) => isOwn(slantOf(sweep, (segment + count) % count)))) {
        const one = sweepSide(sweep, positions, meeting[0]);
        const other = sweepSide(sweep, positions, meeting[1]);
        const scale = a / (1 + dotOf(one, other));
        for (let axis = 0; axis < 3; axis++) point[axis] += scale * (one[axis] + other[axis]);
        return point;
      }
      if (meeting.length !== 1) throw new Error('A mitre of a leg along no axis.');
      const across = sweepSide(sweep, positions, meeting[0]);
      for (let axis = 0; axis < 3; axis++) point[axis] += a * across[axis];
      return point;
    }
    // Segment corner - 1 ends there and segment corner starts there.
    for (const segment of meeting) {
      const [side, way] = sideOfStep(sweep.normal, sweep.steps[(segment + count) % count]);
      point[side] += way * a;
    }
    return point;
  };

  // The flat facets an arc of the path that turns through angle is cut into when the file says nothing of its cut: as many as it
  // takes of at most step each, which is 22.5 degrees (FamilySweepBuilder.Divisions). Data written before the arcs were cut by
  // their chords names a step for each arc.
  const DEFAULT_STEP = Math.PI / 8;
  const ringDivisions = (angle, step) => Math.max(1, Math.ceil(angle / step - 1e-9));

  // How far a division of a shown sweep may turn along an arc (SurfaceRefinement.MaxAngle).
  const SHOWN_STEP = 6 * Math.PI / 180;

  // The equal divisions of an edge that is an arc of a radius (feet) through angle: as many as keep each chord within 1.5945 mm of
  // it, and two at least (FamilySweepBuilder.ArcDivisions).
  const CHORD_DEVIATION = 1.5945 / 304.8;
  const MAX_DIVISIONS = 8192; // FamilySweepBuilder.MaxDivisions
  const arcDivisions = (angle, radius) =>
    Math.max(2, Math.ceil(angle / (2 * Math.acos(Math.max(-1, 1 - CHORD_DEVIATION / radius))) - 1e-9));

  // The lines of both of two cuts of an arc, in order (FamilySweepBuilder.Lines).
  const cutLines = (angle, first, second) => [...new Set([
    ...Array.from({ length: first + 1 }, (_, i) => i * second), ...Array.from({ length: second + 1 }, (_, j) => j * first),
  ])].sort((a, b) => a - b).map((k) => angle * k / (first * second));

  // The quarter arc that rounds a corner of the path, as the circle its centre line is on (FamilySweepBuilder.Ring), or null: the
  // corner is where the legs would meet. The unit vectors start and stop run from the centre to where the arc starts and stops, and
  // a point of the profile at a to the side of the path is radius - q * a from the centre.
  const bendOf = (sweep, positions, corner) => {
    const variable = (sweep.bends ?? [])[corner] ?? -1;
    if (variable < 0) return null;
    const radius = positions[variable];
    if (leansAt(sweep, corner)) {
      // An arc of any turn tangent to both legs: its centre is the radius from each, on the side the path turns to, and it starts
      // and stops the setback short of the corner (FamilySweepBuilder.RingAt).
      const first = sweepRun(sweep, positions, corner - 1);
      const second = sweepRun(sweep, positions, corner);
      const dot = dotOf(first, second);
      const cross = vectorCross(first, second);
      const turning = cross[sweep.normal];
      const size = Math.sqrt(cross[0] * cross[0] + cross[1] * cross[1] + cross[2] * cross[2]);
      const setback = radius * size / (1 + dot);
      const toward = sweepSide(sweep, positions, corner - 1).map((component) => Math.sign(turning) * component);
      const meet = sweepCorner(sweep, positions, corner);
      return {
        normal: sweep.normal, centre: [0, 1, 2].map((axis) => meet[axis] - first[axis] * setback + toward[axis] * radius), radius,
        start: toward.map((component) => -component), stop: first, q: Math.sign(turning), angle: Math.atan2(size, dot),
      };
    }
    // The arc before the first leg of a closed path closes it.
    const [before, after] = [sweep.steps[(corner + sweep.steps.length - 1) % sweep.steps.length], sweep.steps[corner]];
    const centre = sweep.path[corner].map((position) => positions[position]);
    centre[before[0]] -= before[1] * radius;
    centre[after[0]] += after[1] * radius;
    const start = [0, 0, 0];
    const stop = [0, 0, 0];
    start[after[0]] = -after[1];
    stop[before[0]] = before[1];
    return {
      normal: sweep.normal, centre, radius, start, stop, q: sideOfStep(sweep.normal, before)[1] * after[1], angle: Math.PI / 2,
    };
  };

  // The arc that is the whole path, or null (FamilySweepBuilder.TurnRing): it starts where the profile stands, the centre is across
  // the path from there as turn.centre says, and it turns through the angle of its variable.
  const turnOf = (sweep, positions) => {
    if (!sweep.turn) return null;
    const [leaves, vertex, turn] = [sweep.steps[0], sweep.path[0], sweep.turn];
    const radius = positions[turn.radius];
    const centre = vertex.map((position) => positions[position]);
    centre[turn.centre[0]] += turn.centre[1] * radius;
    const start = [0, 0, 0];
    const stop = [0, 0, 0];
    start[turn.centre[0]] = -turn.centre[1];
    stop[leaves[0]] = leaves[1];
    const angle = positions[turn.angle];
    if (turn.mid) {
      // The corner is the middle of the arc: it starts half the angle back, which turns both directions by that much.
      const [cos, sin] = [Math.cos(angle / 2), Math.sin(angle / 2)];
      const first = start.map((m, axis) => cos * m - sin * stop[axis]);
      const second = start.map((m, axis) => sin * m + cos * stop[axis]);
      return { normal: sweep.normal, centre, radius, start: first, stop: second, q: sideOfStep(sweep.normal, leaves)[1] * turn.centre[1], angle };
    }
    return {
      normal: sweep.normal, centre, radius, start, stop, q: sideOfStep(sweep.normal, leaves)[1] * turn.centre[1],
      angle,
    };
  };

  // The arcs of the path whose profile is carried round: the one that is the whole path, then one for each corner a quarter rounds
  // (FamilySweepBuilder.Rings).
  const ringsOf = (sweep, positions) => {
    const rings = [];
    const turned = turnOf(sweep, positions);
    if (turned !== null) rings.push(turned);
    for (let corner = 0; corner < (sweep.bends ?? []).length; corner++) {
      const ring = bendOf(sweep, positions, corner);
      if (ring !== null) rings.push(ring);
    }
    rings.forEach((ring, index) => { ring.step = (sweep.ringSteps ?? [])[index] ?? DEFAULT_STEP; });
    return rings;
  };

  // The direction an arc runs in at the angle theta.
  const ringTangent = (ring, theta) =>
    [0, 1, 2].map((axis) => -Math.sin(theta) * ring.start[axis] + Math.cos(theta) * ring.stop[axis]);

  // The point of the profile at the angle theta of an arc (0 where it starts, ring.angle where it stops).
  const ringPoint = (ring, theta, [a, b]) => {
    const radial = ring.radius - ring.q * a;
    const point = [0, 1, 2].map((axis) =>
      ring.centre[axis] + radial * (Math.cos(theta) * ring.start[axis] + Math.sin(theta) * ring.stop[axis]));
    point[ring.normal] = b;
    return point;
  };

  // The corners of a loop where one arc of the profile ends and the next starts, which are swept into edges
  // (FamilySweepBuilder.Joints).
  const joints = (segments) => segments.map((_, i) => i)
    .filter((i) => segments[i] !== segments[(i + segments.length - 1) % segments.length]);

  // The corner of a facet at the angle theta for a point of the profile: on an edge cut in divisions of its own (0 for no edge) it
  // is on the chord of the division the angle is in (FamilySweepBuilder.Ring.Corner).
  const ringCorner = (ring, theta, point, divisions) => {
    if (divisions === 0) return ringPoint(ring, theta, point);
    const at = theta / ring.angle * divisions;
    const whole = Math.round(at);
    if (Math.abs(at - whole) <= 1e-9) return ringPoint(ring, ring.angle * whole / divisions, point);
    const below = Math.floor(at);
    const from = ringPoint(ring, ring.angle * below / divisions, point);
    const to = ringPoint(ring, ring.angle * (below + 1) / divisions, point);
    return from.map((c, axis) => c + (at - below) * (to[axis] - c));
  };

  // The direction out of the solid at the angle theta of a side of the profile whose outward normal in its plane is [a, b].
  const ringOutward = (ring, theta, a, b) => {
    const outward = [0, 1, 2].map((axis) => -ring.q * a * (Math.cos(theta) * ring.start[axis] + Math.sin(theta) * ring.stop[axis]));
    outward[ring.normal] += b;
    return outward;
  };

  // How far a leg of the path runs between the arcs that round its ends, or the corners it meets at.
  const sweepLength = (sweep, positions, segment) => {
    const [axis, way] = sweep.steps[segment];
    const next = (segment + 1) % sweep.path.length;
    const from = sweepCorner(sweep, positions, segment);
    const to = sweepCorner(sweep, positions, next);
    let length;
    if (slantOf(sweep, segment) !== null) {
      const run = sweepRun(sweep, positions, segment);
      length = [0, 1, 2].reduce((sum, i) => sum + (to[i] - from[i]) * run[i], 0);
    } else {
      length = (to[axis] - from[axis]) * way;
    }
    const bends = sweep.bends ?? [];
    if (bends.length === 0) return length;
    return length - sweepSetback(sweep, positions, segment) - sweepSetback(sweep, positions, next);
  };

  // A leg between two arcs that meet, or the one before an arc that starts the path: it has no length and no faces. Nor has the one
  // step of a path that is an arc and nothing else.
  const sweepEmpty = (sweep, positions, segment) =>
    Boolean(sweep.turn) || (sweep.bends ?? []).length > 0 && Math.abs(sweepLength(sweep, positions, segment)) <= TOLERANCE;

  // The point of the profile where a leg of the path starts or stops. At a corner an arc rounds the leg stops (and the next
  // starts) the radius of the arc short of the corner, square across, and only this leg puts the profile to its side.
  const sweepEnd = (sweep, positions, segment, start, point) => {
    const corner = (start ? segment : segment + 1) % sweep.path.length;
    const bends = sweep.bends ?? [];
    if (bends.length === 0 || bends[corner] < 0) return sweepPoint(sweep, positions, corner, point);
    const [axis, way] = sweep.steps[segment];
    const end = sweepCorner(sweep, positions, corner);
    if (leansAt(sweep, corner)) {
      // Where the arc of any turn starts or stops on this leg, short of the corner by its setback.
      const run = sweepRun(sweep, positions, segment);
      const setback = sweepSetback(sweep, positions, corner);
      for (let i = 0; i < 3; i++) end[i] += (start ? 1 : -1) * run[i] * setback;
      end[sweep.normal] = point[1];
      const across = sweepSide(sweep, positions, segment);
      for (let i = 0; i < 3; i++) end[i] += across[i] * point[0];
      return end;
    }
    end[axis] += (start ? 1 : -1) * way * positions[bends[corner]];
    end[sweep.normal] = point[1];
    const [side, sideWay] = sideOfStep(sweep.normal, sweep.steps[segment]);
    end[side] += sideWay * point[0];
    return end;
  };

  // Where each line of the profile that is carried round an arc is: square to the axis of the arc (0, a ring in a plane), parallel to
  // it (1, a cylinder) or neither (2, a cone). A type that gives a line another kind than the saved one changes the faces.
  const lineKinds = (sweep, positions) => {
    const along = sweep.steps[sweep.on][0];
    const across = 3 - sweep.normal - along;
    const sideFirst = (along + 1) % 3 === across;
    const way = sideOfStep(sweep.normal, sweep.steps[sweep.on])[1];
    const origin = sweepProfileAcross(sweep, positions, across);
    const at = (corner) => {
      const [m, b] = sideFirst ? [positions[corner[(along + 1) % 3]], positions[corner[(along + 2) % 3]]]
        : [positions[corner[(along + 2) % 3]], positions[corner[(along + 1) % 3]]];
      return [way * (m - origin), b];
    };
    return sweep.loops.flatMap((loop, l) => loop.flatMap((corner, i) => {
      if (sweep.arcs !== null && sweep.arcs[l][i] !== null) return [];
      const [first, last] = [at(corner), at(loop[(i + 1) % loop.length])];
      return [Math.abs(last[1] - first[1]) <= TOLERANCE ? 0 : Math.abs(last[0] - first[0]) <= TOLERANCE ? 1 : 2];
    }));
  };

  // A path cut into segments whose one arc turns no more than the largest angle is two legs meeting at a mitre (see
  // FamilySweepBuilder.Legs): the corner where the tangents at the ends of the arc meet and the end of the arc are appended to the
  // positions. Any other sweep stays as it is.
  const legsOf = (sweep, positions) => {
    const ring = sweep.maxSegment > 0 ? turnOf(sweep, positions) : null;
    if (ring === null) return [sweep, positions];
    const radial = (theta) => [0, 1, 2].map((axis) => Math.cos(theta) * ring.start[axis] + Math.sin(theta) * ring.stop[axis]);
    const place = (theta, scale) => radial(theta).map((component, axis) => ring.centre[axis] + scale * component);
    const half = ring.angle / 2;
    const corner = place(half, ring.radius / Math.cos(half));
    const end = place(ring.angle, ring.radius);
    const run = ringTangent(ring, ring.angle);
    const furthest = Math.max(...[0, 1, 2].filter((axis) => axis !== sweep.normal).map((axis) => Math.abs(run[axis])));
    const axisOf = [0, 1, 2].find((axis) => axis !== sweep.normal && Math.abs(run[axis]) >= furthest - 1e-9);
    const at = positions.length;
    const legs = {
      ...sweep,
      turn: undefined,
      path: [sweep.path[0], [at, at + 1, at + 2], [at + 3, at + 4, at + 5]],
      steps: [sweep.steps[0], [axisOf, Math.sign(run[axisOf])]],
      slants: [null, [[[at, at + 1, at + 2], [at + 3, at + 4, at + 5]], axisOf, axisOf, true]],
    };
    return [legs, [...positions, ...corner, ...end]];
  };

  const sweepHolds = (sweep, positions, stored) => {
    if (sweep.maxSegment > 0 && sweep.turn) {
      // Only an arc of up to the largest angle that is not cut in the middle is known (FamilySweepBuilder.Holds).
      if (sweep.turn.mid === true || !(positions[sweep.turn.angle] > TOLERANCE && positions[sweep.turn.angle] <= sweep.maxSegment + TOLERANCE)
        || !(positions[sweep.turn.radius] > TOLERANCE && Number.isFinite(positions[sweep.turn.radius]))) return false;
      const whole = sweep;
      [sweep, positions] = legsOf(whole, positions);
      [, stored] = legsOf(whole, stored);
    }
    if (!radiiHold(sweep.arcs, positions)) return false;
    // A swing turns a leg between none and a quarter, about a start that stays where the file has it (FamilySweepBuilder.Holds).
    if (sweep.swing) {
      const angle = positions[sweep.swing.angle];
      const now = sweepCorner(sweep, positions, 0);
      const was = sweepCorner(sweep, stored, 0);
      if (!(angle >= -TOLERANCE && angle <= Math.PI / 2 + TOLERANCE) || now.some((component, axis) => !(Math.abs(component - was[axis]) <= TOLERANCE))) return false;
    }
    const along = sweep.steps[sweep.on][0];
    if ((sweep.slants ?? []).length > 0 && !slantsHold(sweep, positions, stored)) return false;
    for (const [first, second] of sweep.gaps) {
      for (let axis = 0; axis < 3; axis++) {
        if (axis !== along && !(Math.abs(positions[first[axis]] - positions[second[axis]]) <= TOLERANCE)) return false;
      }
    }
    const profile = sweepProfile(sweep, positions, 0).map((outline) => outline.points);
    if (!outlinesHold(profile, sweepProfile(sweep, stored, 0).map((outline) => outline.points))) return false;

    // How far the profile reaches is read at its corners and at the quarter points of its arcs, where an arc goes furthest
    // along an axis: the facets it is cut into may stop short of that. An arc is [u, v, radius, way, start, quarters, facets], an
    // ellipse has its second semi-axis after them.
    const quartered = sweep.arcs === null ? sweep
      : { ...sweep, arcs: sweep.arcs.map((loop) => loop.map((arc) => (arc === null ? null : [...arc.slice(0, 6), arc[5], ...arc.slice(7)]))) };
    const points = [...sweepProfile(quartered, positions, 0).flatMap((outline) => outline.points), ...sweepExtremes(sweep, positions)];

    // An arc of the path has a radius, and no point of the profile is further from its centre than that. One that turns through
    // an angle of a type turns some, and no more than half a turn: past that the torus meets itself.
    const bends = sweep.bends ?? [];
    for (const ring of ringsOf(sweep, positions)) {
      if (!(ring.radius > TOLERANCE && Number.isFinite(ring.radius))
        || !(ring.angle > TOLERANCE && ring.angle <= Math.PI + TOLERANCE)
        || !(ringDivisions(ring.angle, ring.step) <= MAX_DIVISIONS)
        || points.some(([a]) => !(ring.radius - ring.q * a > TOLERANCE)
          || (sweep.ringsByRule && !(arcDivisions(ring.angle, ring.radius - ring.q * a) <= MAX_DIVISIONS)))) return false;
    }
    if (ringsOf(sweep, positions).length > 0 && lineKinds(sweep, positions).join() !== lineKinds(sweep, stored).join()) return false;
    // The path of an arc that is all of it has no legs.
    if (sweep.turn) return true;
    // The box each segment's profile sweeps, in the order of the axes of the plane of the path, the same for every segment; null
    // where a segment has no length or a point of the profile does not run forward along it (FamilySweepBuilder.Holds).
    const boxesAt = (at, reach, savedReach) => {
      const boxes = [];
      for (let segment = 0; segment < sweep.steps.length; segment++) {
        const [axis, way] = sweep.steps[segment];
        const [side] = sideOfStep(sweep.normal, sweep.steps[segment]);
        const leans = slantOf(sweep, segment) !== null;
        const run = leans ? sweepRun(sweep, at, segment) : [];
        const savedRun = leans ? sweepRun(sweep, stored, segment) : [];
        const advance = (from, to, direction) => (leans
          ? (to[0] - from[0]) * direction[0] + (to[1] - from[1]) * direction[1] + (to[2] - from[2]) * direction[2]
          : (to[axis] - from[axis]) * way);
        // A leg that no line of the file is, the rest of the way to the corner of an arc, stays as long as the arc leaves it.
        const length = sweepLength(sweep, at, segment);
        if (bends.length > 0 && Math.abs(sweepLength(sweep, stored, segment)) <= TOLERANCE) {
          if (!(Math.abs(length) <= TOLERANCE)) return null;
          continue;
        }
        // The path itself too: past its mitres a profile to one side reaches forward along a segment turned round.
        if (!(length > TOLERANCE)) return null;
        const box = [Infinity, Infinity, -Infinity, -Infinity];
        for (let index = 0; index < reach.length; index++) {
          const point = reach[index];
          const from = sweepEnd(sweep, at, segment, true, point);
          const to = sweepEnd(sweep, at, segment, false, point);
          const forward = advance(from, to, run);
          // A point that leaves the leg no length stays so where the saved type has it so: a profile that runs to the middle of a
          // ring meets the mitres there, and past that the leg is turned round.
          if (!(forward > TOLERANCE)
            && !(Math.abs(forward) <= TOLERANCE && index < savedReach.length
              && Math.abs(advance(sweepEnd(sweep, stored, segment, true, savedReach[index]), sweepEnd(sweep, stored, segment, false, savedReach[index]), savedRun)) <= TOLERANCE)) return null;
          // A leg that leans has its box in the axes of the plane of the path themselves.
          const first = leans ? (sweep.normal + 1) % 3 : axis;
          const second = leans ? (sweep.normal + 2) % 3 : side;
          for (const end of [from, to]) {
            box[0] = Math.min(box[0], end[first]);
            box[1] = Math.min(box[1], end[second]);
            box[2] = Math.max(box[2], end[first]);
            box[3] = Math.max(box[3], end[second]);
          }
        }
        boxes.push({ segment, box: leans || axis === (sweep.normal + 1) % 3 ? box : [box[1], box[0], box[3], box[2]] });
      }
      return boxes;
    };
    // Whether two boxes share a point, with slack as much room again round them: a negative one asks for a shared volume.
    const meet = (a, b, slack) => a[0] <= b[2] + slack && b[0] <= a[2] + slack && a[1] <= b[3] + slack && b[1] <= a[3] + slack;
    const savedPoints = [...sweepProfile(quartered, stored, 0).flatMap((outline) => outline.points), ...sweepExtremes(sweep, stored)];
    const boxes = boxesAt(positions, points, savedPoints);
    if (boxes === null) return false;
    let saved = null;
    // Two legs are neighbours only when no leg lies between them, the ones of no length that arcs leave out not counting.
    for (let first = 0; first < boxes.length; first++) {
      for (let second = first + 1; second < boxes.length; second++) {
        if (boxes[second].segment - boxes[first].segment < 2) continue;
        if (sweep.closed && boxes[first].segment === 0 && boxes[second].segment === sweep.steps.length - 1) continue;
        const a = boxes[first].box;
        const b = boxes[second].box;
        if (!meet(a, b, TOLERANCE)) continue;
        // Profiles that only touch share no volume, and may do so where the saved type has them touch the same way: a profile that
        // runs to the middle of a ring, from every leg.
        if (!meet(a, b, -TOLERANCE)) {
          saved ??= boxesAt(stored, savedPoints, savedPoints) ?? [];
          const was = saved.find((item) => item.segment === boxes[first].segment);
          const then = saved.find((item) => item.segment === boxes[second].segment);
          if (was && then && meet(was.box, then.box, TOLERANCE) && !meet(was.box, then.box, -TOLERANCE)) continue;
        }
        return false;
      }
    }
    return true;
  };

  // Whether the caps of the extrusion a path of picked edges is on (capEdgeCaps: its start and end variables; data written before
  // there were such paths has none) lie in the order they have as saved (FamilyContourChecks.KeepsCapOrder).
  const keepsCapOrder = (sweep, positions, stored) => {
    const caps = sweep.capEdgeCaps ?? null;
    return caps === null || (positions[caps[1]] - positions[caps[0]]) * Math.sign(stored[caps[1]] - stored[caps[0]]) > TOLERANCE;
  };

  const check = (model, positions, values) => {
    for (const equation of model.equations) {
      if (!equation.offset && equation.parameter !== null && values.has(equation.parameter)
        && !(values.get(equation.parameter) >= -TOLERANCE)) {
        return refusal('degenerate-geometry', equation.parameter);
      }
    }
    for (const extrusion of model.extrusions) {
      if (!extrusionHolds(extrusion, positions, model.stored)) return refusal('degenerate-geometry', extrusion.id);
    }
    for (const revolution of model.revolutions) {
      if (!revolutionHolds(revolution, positions, model.stored)) return refusal('degenerate-geometry', revolution.id);
    }
    for (const sweep of model.sweeps) {
      if (!sweepHolds(sweep, positions, model.stored) || !keepsCapOrder(sweep, positions, model.stored)) {
        return refusal('degenerate-geometry', sweep.id);
      }
    }
    return null;
  };

  // ---- Faces. A face is { key, outer, inner, normal }; a corner is [x, y, z].

  // The faces of a leaning branch, built in its turned frame, turned back about Y by the lean into that of the family
  // (FamilyTurnedFrame.Back).
  const turnedBack = (faces, angle) => {
    if (!angle) return faces;
    const [cos, sin] = cosSin(angle);
    const turn = (p) => [cos * p[0] - sin * p[2], p[1], sin * p[0] + cos * p[2]];
    return faces.map((face) => ({
      ...face, outer: face.outer.map(turn), inner: face.inner ? face.inner.map((hole) => hole.map(turn)) : face.inner, normal: turn(face.normal),
    }));
  };

  // The faces of a sweep whose leg a labelled angle swings, turned rigidly about the start of its path (FamilySweepBuilder.Swung).
  const swung = (faces, sweep, positions) => {
    const swing = sweep.swing;
    if (!swing) return faces;
    const angle = swing.factor * (positions[swing.angle] - swing.stored);
    if (angle === 0) return faces;
    const [cos, sin] = cosSin(angle);
    const start = sweepCorner(sweep, positions, 0);
    const u = (swing.axis + 1) % 3;
    const v = (swing.axis + 2) % 3;
    const turn = (about) => (p) => {
      const q = [...p];
      const a = p[u] - about[u];
      const b = p[v] - about[v];
      q[u] = about[u] + cos * a - sin * b;
      q[v] = about[v] + sin * a + cos * b;
      return q;
    };
    const around = turn(start);
    const spin = turn([0, 0, 0]);
    return faces.map((face) => ({
      ...face, outer: face.outer.map(around), inner: face.inner ? face.inner.map((hole) => hole.map(around)) : face.inner, normal: spin(face.normal),
    }));
  };

  const extrusionFaces = (extrusion, positions, facetsPerTurn, allOut = false) => {
    const shapes = outlines(extrusion, extrusion.axis, positions, facetsPerTurn);
    const loops = shapes.map((shape) => shape.points);
    const inside = nesting(loops);
    const depth = loops.map((_, loop) => inside.filter((row) => row[loop]).length);
    // 1 for a loop drawn counter-clockwise seen from the end of the axis, -1 for the other way round.
    const turnOf = (loop) => {
      let sum = 0;
      for (let i = 0; i < loop.length; i++) {
        sum += loop[i][0] * loop[(i + 1) % loop.length][1] - loop[(i + 1) % loop.length][0] * loop[i][1];
      }
      return Math.sign(sum);
    };
    const turn = loops.map(turnOf);
    // A blend has the outline of its other profile at its end, whose segments its sides join to those of the start in order.
    const blend = extrusion.blend ?? null;
    const ends = blend === null ? null : outlines(blend, extrusion.axis, positions, facetsPerTurn)[0];
    const pointAt = (corner, along) => {
      const point = [0, 0, 0];
      point[(extrusion.axis + 1) % 3] = corner[0];
      point[(extrusion.axis + 2) % 3] = corner[1];
      point[extrusion.axis] = along;
      return point;
    };
    // The corners of an outline, counter-clockwise (way 1) or clockwise (way -1) seen from the end of the axis.
    const cornersOf = (outline, along, way) => {
      const ring = outline.map((corner) => pointAt(corner, along));
      if (turnOf(outline) !== way) ring.reverse();
      return ring;
    };
    const ringOf = (loop, along, way) => cornersOf(loops[loop], along, way);

    const start = positions[extrusion.start];
    const end = positions[extrusion.end];
    // A blend drawn from the higher profile to the lower one has its faces wound the other way round.
    const flip = blend !== null && end < start ? -1 : 1;
    const faces = [];
    for (let loop = 0; loop < loops.length; loop++) {
      if (depth[loop] % 2 !== 0) continue;
      const holes = loops.map((_, hole) => hole).filter((hole) => inside[loop][hole] && depth[hole] === depth[loop] + 1);
      // The caps of every loop, a circle as any other, face out of the solid.
      for (const [kind, along, way] of [[START_CAP, start, -flip], [END_CAP, end, flip]]) {
        const inward = blend !== null && !allOut && (kind === START_CAP ? blend.startInward : blend.endInward);
        const facing = inward ? -way : way;
        const normal = [0, 0, 0];
        normal[extrusion.axis] = facing;
        faces.push({
          key: keyOf(kind, loop, -1), outer: ends !== null && kind === END_CAP ? cornersOf(ends.points, along, facing) : ringOf(loop, along, facing),
          inner: holes.length > 0 ? holes.map((hole) => ringOf(hole, along, -facing)) : null, normal,
        });
      }
    }
    for (let loop = 0; loop < loops.length; loop++) {
      // The right side of a segment is outside a counter-clockwise loop; the solid of a hole lies outside it.
      const outward = depth[loop] % 2 === 0 ? turn[loop] : -turn[loop];
      if (ends !== null) {
        // Where corners are joined by pairs, a side is a fan from a corner of one profile over a segment of the other.
        for (const [onStart, segment, apex, across] of blend.steps ?? []) {
          // A side between a segment of each profile leans from the one to the other as one of a blend joined segment to segment.
          if (across >= 0) {
            const below = rowOf(loops[loop], shapes[loop].segments, segment);
            const above = rowOf(ends.points, ends.segments, across);
            const cuts = cutsOf(below.length - 1, above.length - 1);
            for (let i = 0; i + 1 < cuts.length; i++) {
              const leaning = [pointAt(atCut(below, cuts[i]), start), pointAt(atCut(below, cuts[i + 1]), start),
                pointAt(atCut(above, cuts[i + 1]), end), pointAt(atCut(above, cuts[i]), end)];
              if (outward * flip < 0) leaning.reverse();
              const [x, y, z] = newell(leaning);
              const size = Math.sqrt(x * x + y * y + z * z);
              faces.push({ key: keyOf(SIDE, loop, segment), outer: leaning, inner: null, normal: [x / size, y / size, z / size] });
            }
            continue;
          }
          const [row, corner] = onStart
            ? [rowOf(loops[loop], shapes[loop].segments, segment), rowOf(ends.points, ends.segments, apex)[0]]
            : [rowOf(ends.points, ends.segments, segment), rowOf(loops[loop], shapes[loop].segments, apex)[0]];
          for (let i = 0; i + 1 < row.length; i++) {
            const fan = onStart ? [pointAt(row[i], start), pointAt(row[i + 1], start), pointAt(corner, end)]
              : [pointAt(corner, start), pointAt(row[i + 1], end), pointAt(row[i], end)];
            if (outward * flip < 0) fan.reverse();
            const [x, y, z] = newell(fan);
            const size = Math.sqrt(x * x + y * y + z * z);
            faces.push({ key: keyOf(SIDE, onStart ? loop : loop + 1, segment), outer: fan, inner: null, normal: [x / size, y / size, z / size] });
          }
        }
        if (blend.steps) continue;
        // The side of a blend leans from a segment at the start to the one at the end it is joined to.
        for (let segment = 0; segment < extrusion.loops[loop].length; segment++) {
          const below = rowOf(loops[loop], shapes[loop].segments, segment);
          const above = rowOf(ends.points, ends.segments, segment);
          const cuts = cutsOf(below.length - 1, above.length - 1);
          for (let i = 0; i + 1 < cuts.length; i++) {
            const leaning = [pointAt(atCut(below, cuts[i]), start), pointAt(atCut(below, cuts[i + 1]), start),
              pointAt(atCut(above, cuts[i + 1]), end), pointAt(atCut(above, cuts[i]), end)];
            if (outward * flip < 0) leaning.reverse();
            const [x, y, z] = newell(leaning);
            const size = Math.sqrt(x * x + y * y + z * z);
            faces.push({ key: keyOf(SIDE, loop, segment), outer: leaning, inner: null, normal: [x / size, y / size, z / size] });
          }
        }
        continue;
      }
      for (let i = 0; i < loops[loop].length; i++) {
        const a = loops[loop][i];
        const b = loops[loop][(i + 1) % loops[loop].length];
        const key = keyOf(SIDE, loop, shapes[loop].segments[i]);
        const length = Math.sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]));
        const normal = [0, 0, 0];
        normal[(extrusion.axis + 1) % 3] = outward * (b[1] - a[1]) / length;
        normal[(extrusion.axis + 2) % 3] = outward * (a[0] - b[0]) / length;
        const quad = [pointAt(a, start), pointAt(b, start), pointAt(b, end), pointAt(a, end)];
        if (outward < 0) quad.reverse();
        // A curved segment is a row of flat faces, which all go by the segment.
        faces.push({ key, outer: quad, inner: null, normal });
      }
    }
    return turnedBack(faces, extrusion.lean ?? 0);
  };

  // The points of an outline from the start of a segment to the start of the next one.
  const rowOf = (points, segments, segment) => {
    const first = segments.indexOf(segment);
    const count = segments.filter((of) => of === segment).length;
    return Array.from({ length: count + 1 }, (_, p) => points[(first + p) % points.length]);
  };

  // A side of a blend joins a segment of `below` facets to one of `above`: a face runs from each point where a facet of either
  // begins to the next such point. The points as fractions [numerator, denominator] of the segment, in turn; each where both
  // have one once.
  const cutsOf = (below, above) => {
    const cuts = [];
    for (let i = 0, j = 0; i <= below;) {
      const order = i * above - j * below;
      if (order <= 0) {
        cuts.push([i, below]);
        if (order === 0) j++;
        i++;
      } else cuts.push([j++, above]);
    }
    return cuts;
  };

  // The point of a row of facets the fraction `cut` of the way along it: on the facet it falls on, as far along that facet.
  const atCut = (row, [numerator, denominator]) => {
    const along = numerator * (row.length - 1);
    if (along % denominator === 0) return row[along / denominator];
    const facet = Math.floor(along / denominator);
    const t = (along % denominator) / denominator;
    const a = row[facet];
    const b = row[facet + 1];
    return [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t];
  };

  const newell = (ring) => {
    let x = 0;
    let y = 0;
    let z = 0;
    for (let i = 0; i < ring.length; i++) {
      const a = ring[i];
      const b = ring[(i + 1) % ring.length];
      x += (a[1] - b[1]) * (a[2] + b[2]);
      y += (a[2] - b[2]) * (a[0] + b[0]);
      z += (a[0] - b[0]) * (a[1] + b[1]);
    }
    return [x, y, z];
  };
  // The sign of the turn of a ring seen from the end of `outward` it faces: positive when counter-clockwise.
  const winding = (ring, outward) => {
    const [x, y, z] = newell(ring);
    return x * outward[0] + y * outward[1] + z * outward[2];
  };

  // An edge of an outline that is not on the axis: its ends and the way out of the solid in the plane of the profile.
  const sidesOf = (revolution, positions, facetsPerTurn) => {
    const shapes = profileOutlines(revolution, positions, facetsPerTurn);
    const loops = shapes.map((shape) => shape.points);
    const inside = nesting(oneSide(loops, sideOfAxis(loops)));
    const sides = [];
    for (let l = 0; l < loops.length; l++) {
      const loop = loops[l];
      // The loop runs counter-clockwise when its area is positive; the solid is then on the left of each line. Inside an odd
      // number of loops it is a hole: the solid is outside it.
      const depth = inside.filter((row) => row[l]).length;
      const turn = Math.sign(areaOfProfile(loop)) * (depth % 2 === 0 ? 1 : -1);
      for (let i = 0; i < loop.length; i++) {
        const [d1, v1] = loop[i];
        const [d2, v2] = loop[(i + 1) % loop.length];
        if (Math.abs(d1) <= TOLERANCE && Math.abs(d2) <= TOLERANCE) continue;
        const dd = d2 - d1;
        const dv = v2 - v1;
        const length = Math.sqrt(dd * dd + dv * dv);
        const key = keyOf(SIDE, l, shapes[l].segments[i]);
        sides.push({ key, d1, v1, d2, v2, outD: turn * dv / length, outV: -turn * dd / length });
      }
    }
    return sides;
  };

  // The angles a turn runs from and to, from where the profile is drawn, positive from the axis across towards the positive end
  // of the normal: a profile on the negative side of the axis turns the other way round for the same angle (Turn).
  const turnOfRevolution = (revolution, positions) => {
    if (revolution.startAngle === undefined) return [0, 2 * Math.PI];
    const side = sideOfAxis(profileOutlines(revolution, positions, 0).map((outline) => outline.points));
    return [side * revolution.startAngle, side * revolution.endAngle];
  };
  // The angles a type turns a revolution to where parameters give them (FamilyRevolution.TurnedBy), C# having refused a type that
  // gives no turn: a whole turn is one whose angles the page is not given.
  const turnedBy = (revolution, values) => {
    if (revolution.startParameter === undefined) return revolution;
    const angleOf = (parameter, stored) => (parameter === null ? stored : revolution.sense * values.get(parameter));
    const start = angleOf(revolution.startParameter, revolution.startAngle);
    const end = angleOf(revolution.endParameter, revolution.endAngle);
    const whole = 2 * Math.PI - Math.abs(end - start) <= 1e-6;
    return { ...revolution, startAngle: whole ? undefined : start, endAngle: whole ? undefined : end };
  };
  // The equal steps a part turn is cut into: as many as it takes of at most those of a whole turn cut into facets.
  const turnSteps = (turn, facets) => Math.max(1, Math.ceil(Math.abs(turn) / (2 * Math.PI) * facets - 1e-9));

  const revolutionFaces = (revolution, positions, facetsPerTurn) => {
    if (revolution.lean) {
      const [flat, now] = flattenRevolution(revolution, positions);
      return carriedBack(revolution, positions, revolutionFaces(flat, now, facetsPerTurn));
    }
    const { axis, normal } = revolution;
    const across = 3 - axis - normal;
    const centre = positions[revolution.axisPosition];
    const plane = positions[revolution.planePosition];
    const facets = Math.max(FACETS, facetsPerTurn);
    const whole = revolution.startAngle === undefined;
    const [from, to] = turnOfRevolution(revolution, positions);
    const steps = whole ? facets : turnSteps(to - from, facets);
    const at = (step) => from + (to - from) * step / steps;
    const pointAt = (d, v, angle) => {
      const point = [0, 0, 0];
      point[axis] = v;
      point[across] = centre + d * Math.cos(angle);
      point[normal] = plane + d * Math.sin(angle);
      return point;
    };
    const wound = (ring, outward, key) => {
      if (winding(ring, outward) < 0) ring.reverse();
      const [x, y, z] = newell(ring);
      const length = Math.sqrt(x * x + y * y + z * z);
      const facing = length > 0 && winding(ring, outward) !== 0 ? [x / length, y / length, z / length] : outward;
      return { key, outer: ring, inner: null, normal: facing };
    };
    // The disc or the ring at a position along the axis: its outer circle and, for a ring, the circle of the hole.
    const flat = (first, second, v, side, outV, key) => {
      const outer = Math.max(first, second);
      const inner = Math.min(first, second);
      const way = side < 0 ? -1 : 1;
      const up = [0, 0, 0];
      up[axis] = Math.sign(outV);
      const circle = (radius) => Array.from({ length: facets }, (_, facet) => pointAt(way * radius, v, at(facet)));
      const face = wound(circle(outer), up, key);
      if (inner > TOLERANCE) {
        const hole = circle(inner);
        // A hole runs the other way round from the outline.
        if (winding(face.outer, up) * winding(hole, up) > 0) hole.reverse();
        face.inner = [hole];
      }
      return face;
    };
    // What a line across the axis turns into in a part turn: the sector between the arc of its end further from the axis and
    // that of the nearer one, or the axis.
    const sector = (d1, d2, v, outV, key) => {
      const [outer, inner] = Math.abs(d1) >= Math.abs(d2) ? [d1, d2] : [d2, d1];
      const ring = Array.from({ length: steps + 1 }, (_, step) => pointAt(outer, v, at(step)));
      if (Math.abs(inner) > TOLERANCE) {
        for (let step = steps; step >= 0; step--) ring.push(pointAt(inner, v, at(step)));
      } else {
        ring.push(pointAt(0, v, 0));
      }
      const up = [0, 0, 0];
      up[axis] = Math.sign(outV);
      return wound(ring, up, key);
    };
    // The profile at each end of a part turn: a face for each loop that is no hole, with the holes in it, facing away from the
    // turn.
    const ends = () => {
      const loops = profileOutlines(revolution, positions, Math.min(facetsPerTurn, PROFILE_FACETS)).map((outline) => outline.points);
      const side = sideOfAxis(loops);
      const inside = nesting(oneSide(loops, side));
      const depth = loops.map((_, loop) => inside.filter((row) => row[loop]).length);
      const placed = (loop, angle) => loops[loop].map(([d, v]) => pointAt(d, v, angle));
      const result = [];
      for (const [kind, angle, away] of [[START_CAP, from, -1], [END_CAP, to, 1]]) {
        // A point of the profile moves along side (-sin, cos) of the angle as the angle grows.
        const sense = away * Math.sign(to - from) * side;
        const outward = [0, 0, 0];
        outward[across] = -sense * Math.sin(angle);
        outward[normal] = sense * Math.cos(angle);
        for (let loop = 0; loop < loops.length; loop++) {
          if (depth[loop] % 2 !== 0) continue;
          const face = wound(placed(loop, angle), outward, keyOf(kind, loop, -1));
          const holes = loops.map((_, hole) => hole).filter((hole) => inside[loop][hole] && depth[hole] === depth[loop] + 1)
            .map((hole) => placed(hole, angle));
          // A hole runs the other way round from the outline.
          for (const hole of holes) if (winding(face.outer, outward) * winding(hole, outward) > 0) hole.reverse();
          if (holes.length > 0) face.inner = holes;
          result.push(face);
        }
      }
      return result;
    };

    const faces = [];
    for (const { key, d1, v1, d2, v2, outD, outV } of sidesOf(revolution, positions, Math.min(facetsPerTurn, PROFILE_FACETS))) {
      if (Math.abs(v2 - v1) <= TOLERANCE) {
        faces.push(whole ? flat(Math.abs(d1), Math.abs(d2), v1, Math.sign(d1 + d2), outV, key) : sector(d1, d2, v1, outV, key));
        continue;
      }
      for (let step = 0; step < steps; step++) {
        const ring = [pointAt(d1, v1, at(step)), pointAt(d1, v1, at(step + 1)), pointAt(d2, v2, at(step + 1)), pointAt(d2, v2, at(step))];
        // The end on the axis is one point.
        if (Math.abs(d1) <= TOLERANCE) ring.splice(1, 1);
        else if (Math.abs(d2) <= TOLERANCE) ring.splice(3, 1);
        // A facet is wound to face along the outward direction of the profile turned to the middle of the facet.
        const middle = at(step + 0.5);
        const outward = [0, 0, 0];
        outward[axis] = outV;
        outward[across] = outD * Math.cos(middle);
        outward[normal] = outD * Math.sin(middle);
        faces.push(wound(ring, outward, key));
      }
    }
    if (!whole) faces.push(...ends());
    return faces;
  };

  // ---- The faces of a sweep (FamilySweepBuilder).

  const samePoint = (a, b) =>
    Math.abs(a[0] - b[0]) <= TOLERANCE && Math.abs(a[1] - b[1]) <= TOLERANCE && Math.abs(a[2] - b[2]) <= TOLERANCE;

  // The faces that pieces of one plane make: the sides two of them share, run both ways, go, and what is left runs round the
  // faces and their holes.
  const joinedFaces = ({ normal, pieces }) => {
    const sides = [];
    for (const piece of pieces) {
      for (let i = 0; i < piece.length; i++) {
        const from = piece[i];
        const to = piece[(i + 1) % piece.length];
        // A side of no length is no side: a piece squeezed to a line (a profile that runs to where the legs meet) has two.
        if (samePoint(from, to)) continue;
        const back = sides.findIndex(([start, end]) => samePoint(start, to) && samePoint(end, from));
        if (back >= 0) sides.splice(back, 1);
        else sides.push([from, to]);
      }
    }
    const rings = [];
    while (sides.length > 0) {
      let [[from, to]] = sides.splice(0, 1);
      const ring = [from];
      while (!samePoint(to, ring[0])) {
        const next = sides.findIndex(([start]) => samePoint(start, to));
        ring.push(to);
        [[, to]] = sides.splice(next, 1);
      }
      rings.push(ring);
    }
    // Seen along the largest part of the normal the plane is flattened, not folded.
    const axis = [1, 2].reduce((best, i) => (Math.abs(normal[i]) > Math.abs(normal[best]) ? i : best), 0);
    const way = Math.sign(normal[axis]);
    const flat = rings.map((ring) => ring.map((point) => [point[(axis + 1) % 3], point[(axis + 2) % 3]]));
    const areas = flat.map(areaOfProfile);
    const inside = nesting(flat);
    const outer = rings.map((_, ring) => ring).filter((ring) => areas[ring] * way > 0);
    // A hole is of the smallest face round it.
    const holeOf = rings.map((_, ring) => ring).filter((ring) => !outer.includes(ring))
      .map((hole) => [hole, outer.filter((ring) => inside[ring][hole]).sort((a, b) => Math.abs(areas[a]) - Math.abs(areas[b]))[0]]);
    return outer.map((ring) => {
      const holes = holeOf.filter(([, of]) => of === ring).map(([hole]) => rings[hole]);
      return { key: SWEEP_KEY, outer: rings[ring], inner: holes.length > 0 ? holes : null, normal };
    });
  };

  // FamilySweepBuilder.SmoothDivisions: edges cut alike keep the corners of the file, no division turning more than SHOWN_STEP.
  const smoothDivisions = (angle, edges) => {
    const needed = Math.ceil(angle / SHOWN_STEP - 1e-9);
    if (edges.length !== 1) return Math.max(needed, ...edges);
    const multiple = Math.ceil(needed / edges[0]) * edges[0];
    return multiple <= MAX_DIVISIONS ? multiple : Math.max(needed, edges[0]);
  };

  const sweepFaces = (sweep, positions, facetsPerTurn) => {
    [sweep, positions] = legsOf(sweep, positions);
    const shapes = sweepProfile(sweep, positions, facetsPerTurn);
    const inside = nesting(shapes.map((shape) => shape.points));
    const depth = shapes.map((_, loop) => inside.filter((row) => row[loop]).length);
    // Outer loops run counter-clockwise and holes clockwise, seen along the segment the profile is drawn on.
    shapes.forEach(({ points, segments }, loop) => {
      if (Math.sign(areaOfProfile(points)) === (depth[loop] % 2 === 0 ? 1 : -1)) return;
      const count = points.length;
      shapes[loop] = { points: [...points].reverse(), segments: segments.map((_, i) => segments[(2 * count - 2 - i) % count]) };
    });

    const flat = [];
    const curved = [];
    const count = sweep.steps.length;
    // The end of the path that is an arc and nothing else is where the arc stops, across it.
    const turned = turnOf(sweep, positions);
    if (!sweep.closed) {
      for (const [segment, corner, way] of [[0, 0, -1], [count - 1, count, 1]]) {
        let normal = [0, 0, 0];
        if (slantOf(sweep, segment) !== null) normal = sweepRun(sweep, positions, segment).map((component) => way * component);
        else normal[sweep.steps[segment][0]] = way * sweep.steps[segment][1];
        // The cap at the stop of the ring; at its start too where the corner is the middle of the arc.
        const ringed = turned !== null && (way > 0 || sweep.turn.mid === true);
        if (ringed) normal = way > 0 ? ringTangent(turned, turned.angle) : ringTangent(turned, 0).map((component) => -component);
        const ring = (loop) => {
          const points = shapes[loop].points.map((point) => ringed
            ? ringPoint(turned, way > 0 ? turned.angle : 0, point) : sweepPoint(sweep, positions, corner, point));
          if (way < 0) points.reverse();
          return points;
        };
        for (let loop = 0; loop < shapes.length; loop++) {
          if (depth[loop] % 2 !== 0) continue;
          const holes = shapes.map((_, hole) => hole).filter((hole) => inside[loop][hole] && depth[hole] === depth[loop] + 1);
          const outer = ring(loop);
          const inner = holes.length > 0 ? holes.map(ring) : null;
          // As the file stores the ends capsTurned names (1 the start, 2 the end; true, of data written before the ends were told
          // apart, both), looking into the solid: the normal and the way the rings run are the other way round.
          if ((sweep.capsTurned === true ? 3 : sweep.capsTurned) & (way < 0 ? 1 : 2)) {
            flat.push({
              key: SWEEP_KEY, outer: outer.reverse(), inner: inner === null ? null : inner.map((hole) => hole.reverse()),
              normal: normal.map((component) => -component),
            });
          } else flat.push({ key: SWEEP_KEY, outer, inner, normal });
        }
      }
    }

    const planes = [];
    for (let segment = 0; segment < count; segment++) {
      const [side, way] = sideOfStep(sweep.normal, sweep.steps[segment]);
      if (sweepEmpty(sweep, positions, segment)) continue;
      const leans = slantOf(sweep, segment) !== null;
      const across = leans ? sweepSide(sweep, positions, segment) : [];
      shapes.forEach(({ points, segments }, loop) => {
        for (let i = 0; i < points.length; i++) {
          const p = points[i];
          const q = points[(i + 1) % points.length];
          const a = q[0] - p[0];
          const b = q[1] - p[1];
          const length = Math.sqrt(a * a + b * b);
          const quad = [sweepEnd(sweep, positions, segment, true, p), sweepEnd(sweep, positions, segment, true, q),
            sweepEnd(sweep, positions, segment, false, q), sweepEnd(sweep, positions, segment, false, p)];
          const normal = [0, 0, 0];
          // Across a side along an axis the part of the normal stays +0, not -0.
          if (leans) {
            if (b !== 0) for (let axis = 0; axis < 3; axis++) normal[axis] = across[axis] * b / length;
          } else if (b !== 0) normal[side] = way * b / length;
          if (a !== 0) normal[sweep.normal] = -a / length;
          if (sweep.arcs !== null && sweep.arcs[loop][segments[i]] !== null) {
            curved.push({ key: SWEEP_KEY, outer: quad, inner: null, normal });
            continue;
          }
          // A line of the profile sweeps a plane along each leg: the one it sweeps level with the plane of the path is the
          // same along all of them.
          const at = normal[0] * quad[0][0] + normal[1] * quad[0][1] + normal[2] * quad[0][2];
          let plane = planes.find((held) => samePoint(held.normal, normal) && Math.abs(held.at - at) <= TOLERANCE);
          if (plane === undefined) planes.push(plane = { normal, at, pieces: [] });
          plane.pieces.push(quad);
        }
      });
    }
    // Round each corner an arc of the path rounds the profile is carried on a quarter turn, in flat facets; along an arc that is the
    // whole path, as far as it turns. Cut as the file cuts it, each arc of the profile has its own divisions. Cut smooth, every
    // corner is on the surface and all the arcs have the divisions of the finest edge, no division turning more than SHOWN_STEP.
    const chords = sweep.ringsByRule && !(facetsPerTurn > 0);
    for (const ring of ringsOf(sweep, positions)) {
      // The edge swept from a corner of the profile is cut by its radius.
      const edge = (point) => arcDivisions(ring.angle, ring.radius - ring.q * point[0]);
      const divisions = sweep.ringsByRule && !chords
        ? smoothDivisions(ring.angle, [...new Set(shapes.flatMap(({ points, segments }) => joints(segments).map((corner) => edge(points[corner]))))])
        : ringDivisions(ring.angle, ring.step);
      const even = Array.from({ length: divisions + 1 }, (_, division) => ring.angle * division / divisions);
      shapes.forEach(({ points, segments }, loop) => {
        const count = points.length;
        const starts = chords ? joints(segments) : [];
        const own = new Array(count).fill(0);
        for (const corner of starts) own[corner] = edge(points[corner]);
        const cuts = new Map(starts.map((corner, at) =>
          [segments[corner], cutLines(ring.angle, own[corner], own[starts[(at + 1) % starts.length]])]));
        for (let i = 0; i < count; i++) {
          const next = (i + 1) % count;
          const p = points[i];
          const q = points[next];
          const a = q[0] - p[0];
          const b = q[1] - p[1];
          const length = Math.sqrt(a * a + b * b);
          // A line of the profile carried round an arc sweeps a ring in a plane (it is square to the axis of the arc), a cylinder
          // (parallel to it) or a cone; the ring is a face of the plane its legs sweep, the others are facets.
          const ringed = (sweep.arcs === null || sweep.arcs[loop][segments[i]] === null) && a !== 0 && Math.abs(b) <= TOLERANCE;
          const lines = chords ? cuts.get(segments[i]) : even;
          for (let division = 0; division + 1 < lines.length; division++) {
            const from = lines[division];
            const to = lines[division + 1];
            const quad = [ringCorner(ring, from, p, own[i]), ringCorner(ring, from, q, own[next]),
              ringCorner(ring, to, q, own[next]), ringCorner(ring, to, p, own[i])];
            // The normal is the one across the diagonals (on chords of two divisions a facet is not quite flat), turned out of the solid.
            const across = vectorCross(vectorMinus(quad[2], quad[0]), vectorMinus(quad[3], quad[1]));
            const outward = ringOutward(ring, (from + to) / 2, b / length, -a / length);
            const sign = Math.sign(across[0] * outward[0] + across[1] * outward[1] + across[2] * outward[2]);
            const size = Math.sqrt(across[0] * across[0] + across[1] * across[1] + across[2] * across[2]);
            const facing = across.map((component) => sign * component / size);
            if (!ringed) {
              curved.push({ key: SWEEP_KEY, outer: quad, inner: null, normal: facing });
              continue;
            }
            // Square to the axis, the normal is the axis exactly.
            const axis = [0, 0, 0];
            axis[sweep.normal] = Math.sign(across[sweep.normal]) * sign;
            const at = axis[sweep.normal] * quad[0][sweep.normal];
            let plane = planes.find((held) => samePoint(held.normal, axis) && Math.abs(held.at - at) <= TOLERANCE);
            if (plane === undefined) planes.push(plane = { normal: axis, at, pieces: [] });
            plane.pieces.push(quad);
          }
        }
      });
    }
    return swung(turnedBack([...flat, ...planes.flatMap(joinedFaces), ...curved], sweep.lean ?? 0), sweep, positions);
  };

  const vectorMinus = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  const vectorCross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

  // ---- A loaded family placed in the family (FamilyNested): the point p of it stands at origin + sum of p[c] basis[c].

  // Where a loaded family stands: a local direction or point in the frame of the host, and a ring of corners, which a mirror winds
  // the other way round (FamilyNested.Place).
  const placerOf = ({ basis }, origin) => {
    const mirrored = basis[0][0] * (basis[1][1] * basis[2][2] - basis[1][2] * basis[2][1])
      - basis[0][1] * (basis[1][0] * basis[2][2] - basis[1][2] * basis[2][0])
      + basis[0][2] * (basis[1][0] * basis[2][1] - basis[1][1] * basis[2][0]) < 0;
    const direction = (local) => [0, 1, 2].map((axis) => local[0] * basis[0][axis] + local[1] * basis[1][axis] + local[2] * basis[2][axis]);
    const point = (local) => direction(local).map((value, axis) => origin[axis] + value);
    const ring = (corners) => {
      const placed = corners.map(point);
      if (mirrored) placed.reverse();
      return placed;
    };
    return { direction, ring };
  };

  const placedFaces = (shape, positions, origin, placement, facetsPerTurn, allOut = false) => {
    const { direction, ring } = placerOf(placement, origin);
    const faces = [];
    const place = (id, built) => {
      for (const face of built) {
        faces.push({
          form: id, key: `${id} ${face.key}`, outer: ring(face.outer),
          inner: face.inner === null ? null : face.inner.map(ring), normal: direction(face.normal),
        });
      }
    };
    // The form that stands for the face the family is placed on is not drawn (NestedShape.StandIn).
    for (const extrusion of shape.extrusions) {
      if (extrusion.id !== shape.standIn) place(extrusion.id, extrusionFaces(extrusion, positions, facetsPerTurn, allOut));
    }
    for (const revolution of shape.revolutions) place(revolution.id, revolutionFaces(revolution, positions, facetsPerTurn));
    for (const sweep of shape.sweeps) place(sweep.id, sweepFaces(sweep, positions, facetsPerTurn));
    // An imported drawing is drawn as its document stores it; its placement supplies the material.
    for (const face of shape.importFaces ?? []) {
      faces.push({
        form: face.form, key: face.key, material: face.material, outer: ring(face.outer),
        inner: face.inner === null ? null : face.inner.map(ring), normal: direction(face.normal),
      });
    }
    return faces;
  };

  // ---- The mesher (GeTess). A point is [x, y]; a contour is a ring of vertices that name points by index.

  const makeContour = (points) => ({ points, head: null, next: null, clockwise: false, flag: 0, tolerance: 0 });
  const addVertex = (contour, index) => {
    const vertex = { index, contour, next: null, previous: null };
    const head = contour.head;
    if (head !== null) {
      head.previous.next = vertex;
      vertex.previous = head.previous;
      head.previous = vertex;
      vertex.next = head;
    } else {
      contour.head = vertex;
      vertex.previous = vertex;
      vertex.next = vertex;
    }
    return vertex;
  };
  const pointOf = (vertex) => vertex.contour.points[vertex.index];
  const isLine = (contour) => contour.head !== null && contour.head.next === contour.head.previous;
  const isTriangle = (contour) => contour.head !== null && contour.head.next.next === contour.head.previous;
  const countOf = (contour) => {
    if (contour.head === null) return 0;
    let n = 0;
    let v = contour.head;
    do { n++; v = v.next; } while (v !== contour.head);
    return n;
  };
  const reverseContour = (contour) => {
    const head = contour.head;
    if (head !== null) {
      let v = head;
      do {
        const old = v.next;
        v.next = v.previous;
        v.previous = old;
        v = old;
      } while (v !== head);
    }
    contour.clockwise = !contour.clockwise;
  };
  const hypot = (x, y) => Math.sqrt(x * x + y * y);

  const maxCoordinate = (contour) => {
    let minX = Number.MAX_VALUE;
    let minY = Number.MAX_VALUE;
    let maxX = -Number.MAX_VALUE;
    let maxY = -Number.MAX_VALUE;
    const head = contour.head;
    if (head !== null) {
      let v = head;
      do {
        const p = pointOf(v);
        minX = Math.min(minX, p[0]);
        maxX = Math.max(maxX, p[0]);
        minY = Math.min(minY, p[1]);
        maxY = Math.max(maxY, p[1]);
        v = v.next;
      } while (v !== head);
    }
    return hypot(maxX - minX, maxY - minY);
  };

  const squareTolerance = (contour, a2, relative) => {
    const head = contour.head;
    let sx = 0;
    let sy = 0;
    let mx = 0;
    let my = 0;
    let minX = Math.abs(pointOf(head)[0]);
    let minY = Math.abs(pointOf(head)[1]);
    let n = 0;
    let v = head;
    do {
      const p = pointOf(v);
      const ax = Math.abs(p[0]);
      const ay = Math.abs(p[1]);
      sx += ax;
      sy += ay;
      minX = Math.min(minX, ax);
      minY = Math.min(minY, ay);
      mx = Math.max(ax, mx);
      my = Math.max(ay, my);
      n++;
      v = v.next;
    } while (v !== head);
    const m = Math.max(my, mx);
    if (relative) {
      const k = (my - minY + mx - minX) * n;
      return Math.max(m * 2.220446049250313e-16 * k * 1000.0, k * a2);
    }
    const sum = m === mx ? sy : sx;
    return Math.max((m + m) * (sum * 2.220446049250313e-16), (sy + sx) * a2);
  };

  const areaOfContour = (contour, relative) => {
    const head = contour.head;
    const first = pointOf(head);
    const x0 = relative ? first[0] : 0.0;
    const y0 = relative ? first[1] : 0.0;
    let sum = 0.0;
    let p = first;
    let v = head;
    do {
      const q = pointOf(v.next);
      sum += (p[1] - y0) * (q[0] - x0) - (q[1] - y0) * (p[0] - x0);
      p = q;
      v = v.next;
    } while (v !== head);
    return sum * 0.5;
  };

  const checkClockwise = (contour, tolerance) => {
    let area = contour.head !== null ? areaOfContour(contour, false) : 0.0;
    let square = contour.head !== null ? squareTolerance(contour, tolerance, false) : 0.0;
    if (area > square || -square > area) {
      contour.clockwise = area >= 0.0;
      return;
    }
    area = contour.head !== null ? areaOfContour(contour, true) : 0.0;
    square = contour.head !== null ? squareTolerance(contour, tolerance, true) : 0.0;
    if (area > square || -square > area) contour.clockwise = area >= 0.0;
    else contour.flag |= 1;
  };

  const removeEqualVertices = (first, tolerance) => {
    for (let contour = first; contour !== null; contour = contour.next) {
      let v = contour.head;
      if (v === null || v === v.next) continue;
      for (;;) {
        let next;
        let found = false;
        for (;;) {
          next = v.next;
          const p = pointOf(v);
          const q = pointOf(next);
          if (hypot(p[0] - q[0], p[1] - q[1]) <= tolerance) { found = true; break; }
          v = next;
          if (next === contour.head) break;
        }
        if (!found) break;
        if (next === contour.head) {
          if (v === contour.head) contour.head = v.next === v ? null : v.next;
          const a = v.previous;
          const b = v.next;
          a.next = b;
          b.previous = a;
          break;
        }
        const a = next.previous;
        const b = next.next;
        a.next = b;
        b.previous = a;
      }
    }
  };

  const isIncoming = (a, b) => {
    const pa = pointOf(a);
    const pp = pointOf(a.previous);
    const pn = pointOf(a.next);
    const pb = pointOf(b);
    const ix = pa[0] - pp[0];
    const iy = pa[1] - pp[1];
    const ox = pa[0] - pn[0];
    const oy = pa[1] - pn[1];
    const wx = pa[0] - pb[0];
    const wy = pa[1] - pb[1];
    const v19 = wy * ix;
    const v20 = wx * iy;
    if (oy * ix - ox * iy >= 0.0) {
      if (v19 - v20 <= 0.0 || wx * oy - wy * ox <= 0.0) return false;
    } else if (v20 - v19 >= 0.0 && wy * ox - wx * oy >= 0.0) return false;
    return true;
  };

  const inRange = (t, lengthSquared, toleranceSquared) =>
    t < 0.0 ? toleranceSquared >= lengthSquared * t * t : t < 1.0 && toleranceSquared < (1.0 - t) * lengthSquared * (1.0 - t);

  // The parameter on a-b at which the segment c-d hits it, or null.
  const segmentHit = (a, b, lengthSquared, c, d, toleranceSquared) => {
    const abx = b[0] - a[0];
    const aby = b[1] - a[1];
    const acx = c[0] - a[0];
    const acy = c[1] - a[1];
    const cr = acy * abx - acx * aby;
    if (cr * cr <= toleranceSquared) {
      const t = (acy * aby + acx * abx) / lengthSquared;
      return inRange(t, lengthSquared, toleranceSquared) ? t : null;
    }
    const cdx = d[0] - c[0];
    const cdy = d[1] - c[1];
    const denominator = cdx * aby - cdy * abx;
    if (denominator * denominator <= toleranceSquared) return null;
    const inverse = 1.0 / denominator;
    const s = inverse * cr;
    const lengthCd = cdy * cdy + cdx * cdx;
    if (s >= 0.0) {
      if (s >= 1.0 || toleranceSquared >= (1.0 - s) * lengthCd * (1.0 - s)) return null;
    } else if (toleranceSquared < lengthCd * s * s) return null;
    const t = (cdx * acy - cdy * acx) * inverse;
    return inRange(t, lengthSquared, toleranceSquared) ? t : null;
  };

  // The edges of the contour chain hit by the segment a-b, sorted by the parameter on it (a stable sort); edges that touch
  // either end (by point index) are skipped.
  const collect = (chain, skipA, a, b, skipB, tolerance, allContours) => {
    const lengthSquared = (a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]);
    const toleranceSquared = tolerance * tolerance;
    const minX = Math.min(a[0], b[0]);
    const maxX = Math.max(a[0], b[0]);
    const minY = Math.min(a[1], b[1]);
    const maxY = Math.max(a[1], b[1]);
    const output = [];
    for (let contour = chain; contour !== null; contour = contour.next) {
      const head = contour.head;
      if (head !== null) {
        let v1 = head;
        do {
          const v2 = v1.next;
          if (!(v1.index === skipA || v2.index === skipA || v1.index === skipB || v2.index === skipB)) {
            const c = pointOf(v1);
            const d = pointOf(v2);
            if ((minX - tolerance <= c[0] || minX - tolerance <= d[0]) && (c[0] <= tolerance + maxX || d[0] <= tolerance + maxX)
              && (minY - tolerance <= c[1] || minY - tolerance <= d[1]) && (c[1] <= tolerance + maxY || d[1] <= tolerance + maxY)) {
              const t = segmentHit(a, b, lengthSquared, c, d, toleranceSquared);
              if (t !== null) output.push({ vertex: v1, t });
            }
          }
          v1 = v2;
        } while (v1 !== head);
      }
      if (!allContours) break;
    }
    for (let i = 1; i < output.length; i++) {
      const x = output[i];
      let j = i - 1;
      while (j >= 0 && output[j].t > x.t) { output[j + 1] = output[j]; j--; }
      output[j + 1] = x;
    }
    return output;
  };

  const chooseTarget = (root, v, list, allContours) => {
    let best = 1e300;
    const tolerance = root.tolerance;
    for (;;) {
      if (list.length === 0) return null;
      const e0 = list[0].vertex;
      const e1 = e0.next;
      if (allContours && e0.contour === v.contour) return null;
      let candidate = null;
      let d0 = best;
      let dist;
      if (e0.previous !== v && isIncoming(e0, v) && isIncoming(v, e0)) {
        const p = pointOf(e0);
        const q = pointOf(v);
        d0 = (p[1] - q[1]) * (p[1] - q[1]) + (p[0] - q[0]) * (p[0] - q[0]);
        candidate = e0;
      }
      if (e1.next !== v && isIncoming(e1, v) && isIncoming(v, e1)) {
        const p = pointOf(e1);
        const q = pointOf(v);
        const d1 = (p[1] - q[1]) * (p[1] - q[1]) + (p[0] - q[0]) * (p[0] - q[0]);
        if (candidate !== null) {
          if (d1 <= d0) { candidate = e1; dist = d1; } else dist = d0;
        } else { candidate = e1; dist = d1; }
      } else if (candidate !== null) dist = d0;
      else {
        if (list.length <= 1) return null;
        const second = list[1].vertex;
        if (list[0].vertex.index !== second.next.index || list[0].vertex.next.index !== second.index) return null;
        list = list.slice(1);
        continue;
      }
      if (dist >= best || (dist <= tolerance && -tolerance <= dist)) return null;
      best = dist;
      const next = collect(root, v.index, pointOf(v), pointOf(candidate), candidate.index, tolerance, allContours);
      if (next.length === 0) return candidate;
      list = next;
    }
  };

  const relabel = (contour) => {
    const head = contour.head;
    if (head === null) return;
    let v = head;
    do { v.contour = contour; v = v.next; } while (v !== head);
  };

  // c keeps [v..w], a new contour [w..v] is inserted behind it.
  const splitPolygon = (c, v, w) => {
    const n = makeContour(c.points);
    n.clockwise = c.clockwise;
    c.head = v;
    addVertex(c, v.index);
    c.head = w;
    addVertex(c, w.index);
    const v10 = w.previous;
    const v11 = v.previous;
    v10.next = v;
    v.previous = v10;
    v11.next = w;
    w.previous = v11;
    n.head = w;
    n.next = c.next;
    c.next = n;
    c.head = v;
    relabel(n);
    relabel(c);
  };

  const concatContours = (self, a2, other, a4) => {
    self.head = a2;
    addVertex(self, a2.index);
    other.head = a4;
    addVertex(other, a4.index);
    const v7 = self.head;
    const v8 = other.head;
    const v9 = v7.previous;
    const v10 = v8.previous;
    v9.next = v8;
    v8.previous = v9;
    v10.next = v7;
    v7.previous = v10;
    relabel(self);
    other.head = null;
  };

  // The ray test of normalize and breakToConvex: a reflex vertex (turn below 0.1) shoots a ray of the length `reach`.
  const rayFor = (v, tolerance, reach) => {
    const p = pointOf(v);
    const previous = pointOf(v.previous);
    const next = pointOf(v.next);
    const ay = p[1] - previous[1];
    const ax = p[0] - previous[0];
    const la2 = ay * ay + ax * ax;
    const tolerance2 = tolerance * tolerance;
    if (!(la2 > tolerance2 || -tolerance2 > la2)) return null;
    const by = p[1] - next[1];
    const bx = p[0] - next[0];
    const lb2 = by * by + bx * bx;
    if (!(lb2 > tolerance2 || -tolerance2 > lb2)) return null;
    const v24 = Math.sqrt(lb2 * la2);
    const v25 = (by * ax - ay * bx) / v24;
    if (!(v25 <= 0.1 && (v25 <= 0.0 || by * ay + bx * ax <= 0.0))) return null;
    if (v25 >= -0.2) {
      const la = Math.sqrt(la2);
      const v29 = -reach / la;
      return [p[0] - ay * v29, v29 * ax + p[1]];
    }
    let dx = bx + ax;
    let dy = by + ay;
    const length = hypot(dx, dy);
    if (length > tolerance) { dx /= length; dy /= length; }
    return [reach * dx + p[0], reach * dy + p[1]];
  };

  const segmentParameter = (a, b, p) => {
    const abx = b[0] - a[0];
    const aby = b[1] - a[1];
    const l2 = abx * abx + aby * aby;
    if (l2 === 0.0) return [0.0, hypot(p[0] - a[0], p[1] - a[1])];
    const t = ((p[0] - a[0]) * abx + (p[1] - a[1]) * aby) / l2;
    const clamped = Math.min(1.0, Math.max(0.0, t));
    return [t, hypot(p[0] - (a[0] + abx * clamped), p[1] - (a[1] + aby * clamped))];
  };

  // A vertex that lies on a non adjacent edge pinches the contour: it is cut into two contours at that point.
  const splitOnCoincidentPoint = (c) => {
    let v3 = c.head;
    do {
      let v4 = v3.next.next;
      let v5 = v4.next;
      const v6 = v3.previous;
      const p = pointOf(v3);
      for (;;) {
        const [t, dist] = segmentParameter(pointOf(v4), pointOf(v5), p);
        if (dist <= 1e-10) {
          c.flag &= ~1;
          if (Math.abs(t - 1.0) > 1e-10) {
            c.head = v5;
            v5 = addVertex(c, v3.index);
          }
          const n = makeContour(c.points);
          n.clockwise = c.clockwise;
          const a = v3.previous;
          c.head = a;
          a.next = v5;
          v5.previous = a;
          v4.next = v3;
          v3.previous = v4;
          n.head = v3;
          n.next = c.next;
          c.next = n;
          relabel(n);
          relabel(c);
          return true;
        }
        v4 = v5;
        v5 = v5.next;
        if (v4 === v6) break;
      }
      v3 = v3.next;
    } while (v3 !== c.head);
    return false;
  };

  const breakToConvex = (root, maxc) => {
    const reach = maxc * 1.1;
    for (let c = root; c !== null; c = c.next) {
      c.tolerance = root.tolerance;
      while (!isLine(c) && !isTriangle(c)) {
        let v = c.head;
        let w = null;
        if (v !== null) {
          for (;;) {
            const ray = rayFor(v, root.tolerance, reach);
            if (ray !== null) {
              c.flag |= 1;
              const list = collect(c, v.index, pointOf(v), ray, -1, root.tolerance, false);
              if (list.length > 0) {
                w = chooseTarget(c, v, list, false);
                if (w !== null) break;
              }
            }
            v = v.next;
            if (v === c.head) break;
          }
        }
        if (w !== null) {
          c.flag &= ~1;
          splitPolygon(c, v, w);
          continue;
        }
        if ((c.flag & 1) === 0 || !splitOnCoincidentPoint(c)) break;
      }
    }
  };

  // Removes equal vertices, fixes the orientation (outer clockwise, holes counter-clockwise) and merges the holes into the
  // outer contour by bridges. False when the outer contour has no area.
  const normalize = (root, maxc, tolerance) => {
    const reach = maxc * 1.1;
    removeEqualVertices(root, root.tolerance);
    checkClockwise(root, tolerance);
    if ((root.flag & 1) !== 0) return false;
    if (!root.clockwise) reverseContour(root);
    for (let h = root.next; h !== null; h = h.next) {
      checkClockwise(h, tolerance);
      if (h.clockwise) reverseContour(h);
    }
    let hole = root.next;
    while (hole !== null) {
      let flipped = false;
      let v = hole.head;
      if (v === null || v.next === v.previous) {
        hole = hole.next;
        root.next = hole;
        continue;
      }
      let w = null;
      for (;;) {
        let list = [];
        const ray = rayFor(v, root.tolerance, reach);
        if (ray !== null) {
          list = collect(root, v.index, pointOf(v), ray, -1, root.tolerance, true);
          if (list.length > 0 && list[0].vertex.contour !== hole) {
            w = chooseTarget(root, v, list, true);
            if (w !== null) break;
          }
        }
        v = v.next;
        if (v === hole.head) {
          root.flag |= 2;
          let count = 1;
          for (let k = 1; k < list.length; k++) if (list[k].vertex.contour === hole) count++;
          if ((count & 1) === 0 || flipped) {
            hole = hole.next;
            root.next = hole;
            w = null;
            break;
          }
          reverseContour(hole);
          flipped = true;
          v = hole.head.next;
        }
      }
      if (w === null) continue;
      const target = w.contour;
      if (target === root) {
        concatContours(root, w, hole, v);
        hole = hole.next;
        root.next = hole;
      } else {
        concatContours(hole, v, target, w);
        let i = hole.next;
        let previous = hole;
        while (i !== target) { previous = i; i = i.next; }
        previous.next = target.next;
        target.next = null;
        hole = root.next;
      }
    }
    return true;
  };

  const convexPieces = (points, loops) => {
    let root = null;
    let previous = null;
    for (const loop of loops) {
      const c = makeContour(points);
      for (const index of loop) addVertex(c, index);
      if (root === null) root = c;
      else previous.next = c;
      previous = c;
    }
    const pieces = [];
    if (root === null) return pieces;
    const maxc = maxCoordinate(root);
    root.tolerance = Math.min(-MESHER_TOLERANCE, maxc * 1e-9);
    if (normalize(root, maxc, MESHER_TOLERANCE)) breakToConvex(root, maxc);
    for (let c = root; c !== null; c = c.next) {
      const count = countOf(c);
      if (count < 3) continue;
      const piece = [];
      let v = c.head;
      for (let i = 0; i < count; i++, v = v.next) piece.push(v.index);
      pieces.push(piece);
    }
    return pieces;
  };

  const signedArea = (polygon) => {
    let sum = 0.0;
    for (let i = 0; i < polygon.length; i++) {
      const a = polygon[i];
      const b = polygon[(i + 1) % polygon.length];
      sum += a[0] * b[1] - b[0] * a[1];
    }
    return sum / 2;
  };

  const insideEvenOdd = (point, polygon) => {
    let inside = false;
    for (let i = 0; i < polygon.length; i++) {
      const a = polygon[i];
      const b = polygon[(i + 1) % polygon.length];
      if ((a[1] > point[1]) !== (b[1] > point[1]) && a[0] + (point[1] - a[1]) * (b[0] - a[0]) / (b[1] - a[1]) > point[0]) {
        inside = !inside;
      }
    }
    return inside;
  };

  const CONTACT_ROUNDOFF = 4 * Number.EPSILON;
  const faceSegmentContact = (a, b, p) => {
    const dx = b[0] - a[0], dy = b[1] - a[1], length2 = dx * dx + dy * dy;
    const t = length2 === 0 ? 0 : ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / length2;
    const near = t <= .5 ? a : b;
    const px = p[0] - near[0], py = p[1] - near[1];
    if (length2 === 0 || t < 0 || t > 1) return hypot(px, py) <= -MESHER_TOLERANCE ? t : NaN;

    // Bound roundoff in the perpendicular determinant, not by the size of the along-edge coordinates.
    const errorX = Math.abs(p[0]) + (1 - t) * Math.abs(a[0]) + t * Math.abs(b[0]);
    const errorY = Math.abs(p[1]) + (1 - t) * Math.abs(a[1]) + t * Math.abs(b[1]);
    const tolerance = Math.max(-MESHER_TOLERANCE * Math.sqrt(length2),
      CONTACT_ROUNDOFF * (Math.abs(dx) * errorY + Math.abs(dy) * errorX));
    return Math.abs(dx * py - dy * px) <= tolerance ? t : NaN;
  };

  // -1: exterior, 0: interior, 1: touches the boundary.
  const ringLocation = (points, ring, outline) => {
    const tolerance = -MESHER_TOLERANCE;
    if (ring.length === 0) return 0;
    let left = points[ring[0]][0], right = left, bottom = points[ring[0]][1], top = bottom;
    for (const i of ring) {
      const [x,y] = points[i];
      left = Math.min(left, x); right = Math.max(right, x);
      bottom = Math.min(bottom, y); top = Math.max(top, y);
    }
    let scale = Math.max(Math.abs(left), Math.abs(right), Math.abs(bottom), Math.abs(top));
    for (const [x,y] of outline) scale = Math.max(scale, Math.abs(x), Math.abs(y));
    // Box padding only; contact is still decided in the perpendicular direction of each edge.
    const pad = Math.max(tolerance, 4 * CONTACT_ROUNDOFF * scale);
    const candidates = [];
    for (let i = 0; i < outline.length; i++) {
      const a = outline[i], b = outline[(i + 1) % outline.length];
      const minX = Math.min(a[0], b[0]) - pad, maxX = Math.max(a[0], b[0]) + pad;
      const minY = Math.min(a[1], b[1]) - pad, maxY = Math.max(a[1], b[1]) + pad;
      if (minX <= right && maxX >= left && minY <= top && maxY >= bottom) candidates.push({i, minX, maxX, minY, maxY});
    }
    // When the whole ring box misses the boundary, one point classifies the connected ring.
    if (candidates.length === 0) return insideEvenOdd(points[ring[0]], outline) ? 0 : -1;

    const onBoundary = (p) => candidates.some(({i, minX, maxX, minY, maxY}) =>
      p[0] >= minX && p[0] <= maxX && p[1] >= minY && p[1] <= maxY &&
      !Number.isNaN(faceSegmentContact(outline[i], outline[(i + 1) % outline.length], p)));
    let location = 0;
    for (const i of ring) {
      if (onBoundary(points[i])) location = 1;
      else if (!insideEvenOdd(points[i], outline)) return -1;
    }

    // Test each interval between contacts: an edge can leave and reenter a concave outline.
    for (let i = 0; i < ring.length; i++) {
      const a = points[ring[i]];
      const b = points[ring[(i + 1) % ring.length]];
      const dx = b[0] - a[0], dy = b[1] - a[1], length = hypot(dx, dy);
      if (length <= tolerance) continue;
      const left = Math.min(a[0], b[0]), right = Math.max(a[0], b[0]);
      const bottom = Math.min(a[1], b[1]), top = Math.max(a[1], b[1]);
      const cuts = [];
      const addCut = (x, y) => {
        const t = ((x - a[0]) * dx + (y - a[1]) * dy) / (length * length);
        if (t > 0 && t < 1) cuts.push(t);
      };
      let overlaps = false;
      for (const {i: j, minX, maxX, minY, maxY} of candidates) {
        if (minX > right || maxX < left || minY > top || maxY < bottom) continue;
        overlaps = true;
        const p = outline[j];
        const q = outline[(j + 1) % outline.length];
        const sideP = dx * (p[1] - a[1]) - dy * (p[0] - a[0]);
        const sideQ = dx * (q[1] - a[1]) - dy * (q[0] - a[0]);
        const cut = faceSegmentContact(a, b, p);
        if (cut > 0 && cut < 1) cuts.push(cut);
        if ((sideP < 0 && sideQ > 0) || (sideP > 0 && sideQ < 0)) {
          const t = sideP / (sideP - sideQ);
          addCut(p[0] + t * (q[0] - p[0]), p[1] + t * (q[1] - p[1]));
        }
      }
      if (!overlaps) continue;
      const insideBetween = (from, to) => {
        const t = (from + to) / 2;
        const p = [a[0] + t * dx, a[1] + t * dy];
        return insideEvenOdd(p, outline) || onBoundary(p);
      };
      let previous = 0;
      if (cuts.length > 0) location = 1;
      for (const cut of cuts.sort((p, q) => p - q)) {
        if (!insideBetween(previous, cut)) return -1;
        previous = cut;
      }
      if (!insideBetween(previous, 1)) return -1;
    }
    return location;
  };

  // Align the subdivisions of a shared boundary and cancel its opposite edges.
  const spliceNotch = (points, outline, hole) => {
    const tolerance = -MESHER_TOLERANCE;
    const near = (a, b) => a === b || hypot(points[a][0] - points[b][0], points[a][1] - points[b][1]) <= tolerance;
    const alignedHole = hole.map((i) => outline.find((corner) => near(i, corner)) ?? i);
    const split = (ring, other) => {
      const result = [];
      for (let i = 0; i < ring.length; i++) {
        const a = ring[i], b = ring[(i + 1) % ring.length];
        if (near(a, b)) continue;
        result.push(a);
        const cuts = [];
        for (const corner of other) {
          const t = faceSegmentContact(points[a], points[b], points[corner]);
          if (t > 0 && t < 1 && !near(a, corner) && !near(b, corner)) cuts.push([t, corner]);
        }
        for (const [, corner] of cuts.sort((p, q) => p[0] - q[0] || p[1] - q[1])) {
          if (!near(result[result.length - 1], corner)) result.push(corner);
        }
      }
      return result;
    };

    const outerSplit = split(outline, alignedHole);
    const holeSplit = split(alignedHole, outline);
    if (outerSplit.length < 3 || holeSplit.length < 3) return null;
    const areaOf = (ring) => signedArea(ring.map((i) => points[i]));
    if ((areaOf(outerSplit) > 0) === (areaOf(holeSplit) > 0)) holeSplit.reverse();

    const outerEdges = new Map();
    for (let i = 0; i < outerSplit.length; i++) {
      const key = `${outerSplit[i]} ${outerSplit[(i + 1) % outerSplit.length]}`;
      if (outerEdges.has(key)) return null;
      outerEdges.set(key, i);
    }
    const total = outerSplit.length + holeSplit.length;
    let remaining = total;
    const opposite = new Int32Array(total).fill(-1);
    for (let i = 0; i < holeSplit.length; i++) {
      const key = `${holeSplit[(i + 1) % holeSplit.length]} ${holeSplit[i]}`;
      const edge = outerEdges.get(key);
      if (edge === undefined) continue;
      outerEdges.delete(key);
      const innerEdge = outerSplit.length + i;
      opposite[edge] = innerEdge;
      opposite[innerEdge] = edge;
      remaining -= 2;
    }
    if (remaining === total || remaining < 3) return null;

    const outlines = [];
    const visited = new Uint8Array(total);
    const next = (i) => i === outerSplit.length - 1 ? 0 : i === total - 1 ? outerSplit.length : i + 1;
    for (let start = 0; start < total; start++) {
      if (opposite[start] >= 0 || visited[start]) continue;
      const cycle = [];
      let current = start;
      do {
        visited[current] = 1;
        cycle.push(current < outerSplit.length ? outerSplit[current] : holeSplit[current - outerSplit.length]);
        current = next(current);
        // On a cancelled edge, continue from its opposite edge on the other ring.
        while (opposite[current] >= 0) current = next(opposite[current]);
      } while (current !== start);
      if (cycle.length < 3) return null;
      outlines.push(cycle);
    }
    return outlines;
  };

  // Reject holes that reach outside the outline, but allow boundary contact.
  const triangulateFace = (points, loops, rejected = new Set()) => {
    const triangles = [];
    const addRegion = (region) => {
      for (const piece of convexPieces(points, region)) {
        for (let j = 1; j < piece.length - 1; j++) triangles.push(piece[0], piece[j], piece[j + 1]);
      }
    };
    if (loops.length <= 1) addRegion(loops);
    else {
      const outline = loops[0].map((index) => points[index]);
      const accepted = [loops[0]], outlines = [loops[0]], unspliced = [];
      const trySplice = (hole) => {
        for (let i = 0; i < outlines.length; i++) {
          const ring = outlines[i];
          if (ring !== loops[0] && ringLocation(points, hole, ring.map((index) => points[index])) !== 1) continue;
          const cycles = spliceNotch(points, ring, hole);
          if (cycles === null) continue;
          outlines[i] = cycles[0];
          for (let j = 1; j < cycles.length; j++) outlines.splice(i + j, 0, cycles[j]);
          return true;
        }
        return false;
      };
      for (let i = 1; i < loops.length; i++) {
        const hole = loops[i], location = ringLocation(points, hole, outline);
        if (location < 0) {
          rejected.add(i);
          continue;
        }
        accepted.push(hole);
        if (location === 1 && trySplice(hole)) continue;
        unspliced.push(hole);
      }
      if (outlines.length === 1) addRegion([outlines[0], ...unspliced]);
      else {
        // Assign remaining holes only after all of the boundary cuts have been applied.
        const polygons = outlines.map((ring) => ring.map((index) => points[index]));
        const regions = outlines.map((ring) => [ring]);
        for (const hole of unspliced) {
          const owner = polygons.findIndex((polygon) => ringLocation(points, hole, polygon) >= 0);
          if (owner < 0) {
            addRegion(accepted);
            return triangles;
          }
          regions[owner].push(hole);
        }
        for (const region of regions) addRegion(region);
      }
    }
    return triangles;
  };

  // ---- Solid forms joined, less the voids cut out of them (FamilyCombine).

  // The faces of the union of the solids less the union of the voids; each solid face has its material. Null where a side of
  // a piece cannot be told, where the solids a wall of a cut bounds are not of one material, or where what is kept is not
  // closed.
  const joinForms = (() => {
    const SAME = 1e-7; // feet: points and planes nearer than this are one
    const ASIDE = 1e-6; // feet: how far off a face its two sides are asked about
    // Feet: no wall of a form is this thin. The facets of one round cut from another start are nearer, up to a radius of ten feet.
    const SKIN = 1e-4;
    const WELD = SKIN / 10; // feet: corners of the sides a join leaves open are one when nearer than this
    const ON_SIDE = 1e-9; // of a triangle: a ray this near a side of one does not count its crossings
    // Directions no face of a form runs along or looks across, tried in turn.
    const RAYS = [
      [0.3141592653, 0.5772156649, 0.7539822368], [-0.6180339887, 0.2718281828, 0.7373],
      [0.4142135623, -0.7320508075, 0.2360679775], [-0.1428571428, -0.4829, -0.8660254037],
    ];

    const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    const unit = (a) => {
      const length = Math.sqrt(dot(a, a));
      return [a[0] / length, a[1] / length, a[2] / length];
    };
    // Where a point is across the first ray.
    const RIGHT = unit(vectorCross(RAYS[0], [1, 0, 0]));
    const UP = unit(vectorCross(RAYS[0], RIGHT));

    const apart = (a, b) => Math.sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
    const fromSide = (point, a, b) => {
      const dx = b[0] - a[0];
      const dy = b[1] - a[1];
      const length = dx * dx + dy * dy;
      const t = length > 0 ? Math.min(Math.max(((point[0] - a[0]) * dx + (point[1] - a[1]) * dy) / length, 0), 1) : 0;
      return apart(point, [a[0] + t * dx, a[1] + t * dy]);
    };
    const insideLoops = (point, loops) => loops.reduce((inside, loop) => inside !== insideEvenOdd(point, loop), false);
    const project = (face, point) => {
      const from = vectorMinus(point, face.origin);
      return [dot(from, face.u), dot(from, face.v)];
    };
    const inSpace = (face, [x, y]) => [0, 1, 2].map((axis) => face.origin[axis] + x * face.u[axis] + y * face.v[axis]);
    const overlap = (low, high, otherLow, otherHigh) =>
      [0, 1, 2].every((axis) => low[axis] <= otherHigh[axis] + ASIDE && otherLow[axis] <= high[axis] + ASIDE);

    const trianglesOf = (loops) => {
      const points = [];
      const numbers = loops.map((loop) => loop.map((point) => points.push(point) - 1));
      return triangulateFace(points, numbers);
    };

    // How the corners of a triangle are weighed for a point inside it: its middle, then points off the lines through the middle.
    const WEIGHTS = [[1, 1, 1], [6, 3, 1], [1, 6, 3], [3, 1, 6]];

    // A point well inside a piece, in the largest triangle that has one with all the room asked for (1); where none in the sixteen
    // largest has, the one with the most, the middle of the largest triangle where none has any (0). Null for a piece without area.
    const inner = (loops, room = () => 1) => {
      const points = loops.flat();
      const numbers = trianglesOf(loops);
      const triangles = [];
      for (let i = 0; i < numbers.length; i += 3) {
        const p = points[numbers[i]];
        const q = points[numbers[i + 1]];
        const r = points[numbers[i + 2]];
        const area = Math.abs((q[0] - p[0]) * (r[1] - p[1]) - (q[1] - p[1]) * (r[0] - p[0]));
        if (area > 0) triangles.push({ p, q, r, area });
      }
      triangles.sort((a, b) => b.area - a.area);
      let best = null;
      let most = 0;
      for (const { p, q, r } of triangles.slice(0, 16)) {
        for (const [a, b, c] of WEIGHTS) {
          const at = [(a * p[0] + b * q[0] + c * r[0]) / (a + b + c), (a * p[1] + b * q[1] + c * r[1]) / (a + b + c)];
          const has = room(at);
          if (has >= 1) return at;
          if (best !== null && !(has > most)) continue;
          [best, most] = [at, has];
        }
      }
      return best;
    };

    // How far the face is from the point, at least; no more than twice as far as the sides of a piece are asked about.
    const gapTo = (face, point) => {
      const gap = Math.abs(dot(vectorMinus(point, face.origin), face.normal));
      if (gap >= 2 * ASIDE) return 2 * ASIDE;
      const at = project(face, point);
      if (insideLoops(at, face.flat)) return gap;
      let beside = Infinity;
      for (const ring of face.flat) {
        ring.forEach((corner, k) => { beside = Math.min(beside, fromSide(at, corner, ring[(k + 1) % ring.length])); });
      }
      return Math.min(Math.max(gap, beside), 2 * ASIDE);
    };

    // Boxes kept in a tree, so that those a test holds for are found without trying each: a form can have tens of thousands
    // of faces. The test must hold for a box around one it holds for. Gives the numbers of the boxes, rising.
    const boxTree = (lows, highs) => {
      const order = lows.map((_, box) => box);
      const grow = (from, to) => {
        const low = lows[order[from]].slice();
        const high = highs[order[from]].slice();
        for (let i = from + 1; i < to; i++) {
          for (let axis = 0; axis < low.length; axis++) {
            low[axis] = Math.min(low[axis], lows[order[i]][axis]);
            high[axis] = Math.max(high[axis], highs[order[i]][axis]);
          }
        }
        const branch = { low, high, from, to, halves: null };
        if (to - from <= 8) return branch;
        // Halved across the longest side.
        let longest = 0;
        for (let axis = 1; axis < low.length; axis++) {
          if (high[axis] - low[axis] > high[longest] - low[longest]) longest = axis;
        }
        const sorted = order.slice(from, to)
          .sort((a, b) => (lows[a][longest] + highs[a][longest]) - (lows[b][longest] + highs[b][longest]));
        for (let i = from; i < to; i++) order[i] = sorted[i - from];
        const half = Math.floor((from + to) / 2);
        branch.halves = [grow(from, half), grow(half, to)];
        return branch;
      };
      const root = lows.length > 0 ? grow(0, lows.length) : null;
      return (holds) => {
        const found = [];
        const visit = ({ low, high, from, to, halves }) => {
          if (!holds(low, high)) return;
          if (halves) {
            visit(halves[0]);
            visit(halves[1]);
            return;
          }
          for (let i = from; i < to; i++) if (holds(lows[order[i]], highs[order[i]])) found.push(order[i]);
        };
        if (root) visit(root);
        return found.sort((a, b) => a - b);
      };
    };

    const read = (faces, isVoid) => {
      const body = {
        isVoid, material: null, faces: [], triangles: [],
        low: [Number.MAX_VALUE, Number.MAX_VALUE, Number.MAX_VALUE], high: [-Number.MAX_VALUE, -Number.MAX_VALUE, -Number.MAX_VALUE],
      };
      // The boxes of the triangles seen along the first ray.
      const seenLow = [];
      const seenHigh = [];
      for (const source of faces) {
        const { outer } = source;
        if (outer.length < 3) continue;
        const loops = [outer, ...(source.inner ?? []).filter((ring) => ring.length >= 3)].map((ring) => ring.slice());
        let normal = newell(outer.map((point) => vectorMinus(point, outer[0])));
        const length = Math.sqrt(dot(normal, normal));
        if (!(length > 0)) continue;
        const sign = dot(normal, source.normal) < 0 ? -1 : 1;
        normal = [sign * normal[0] / length, sign * normal[1] / length, sign * normal[2] / length];
        // In-plane axes u, v with u x v = n.
        const helper = Math.abs(normal[0]) <= Math.abs(normal[1]) && Math.abs(normal[0]) <= Math.abs(normal[2]) ? [1, 0, 0]
          : Math.abs(normal[1]) <= Math.abs(normal[2]) ? [0, 1, 0] : [0, 0, 1];
        const u = unit(vectorCross(helper, normal));
        const face = {
          source, origin: outer[0], normal, u, v: vectorCross(normal, u), loops, flat: [],
          low: [Number.MAX_VALUE, Number.MAX_VALUE, Number.MAX_VALUE], high: [-Number.MAX_VALUE, -Number.MAX_VALUE, -Number.MAX_VALUE],
        };
        // The outline counter-clockwise about the normal, then the holes the other way round.
        for (let ring = 0; ring < loops.length; ring++) {
          const flat = loops[ring].map((point) => project(face, point));
          if ((signedArea(flat) < 0) === (ring === 0)) {
            flat.reverse();
            loops[ring].reverse();
          }
          face.flat.push(flat);
        }
        for (const point of outer) {
          for (let axis = 0; axis < 3; axis++) {
            face.low[axis] = Math.min(face.low[axis], point[axis]);
            face.high[axis] = Math.max(face.high[axis], point[axis]);
            body.low[axis] = Math.min(body.low[axis], point[axis]);
            body.high[axis] = Math.max(body.high[axis], point[axis]);
          }
        }
        body.faces.push(face);
        const corners = loops.flat();
        const triangles = trianglesOf(face.flat);
        for (let i = 0; i < triangles.length; i += 3) {
          const [a, b, c] = [corners[triangles[i]], corners[triangles[i + 1]], corners[triangles[i + 2]]];
          const x = [dot(a, RIGHT), dot(b, RIGHT), dot(c, RIGHT)];
          const y = [dot(a, UP), dot(b, UP), dot(c, UP)];
          body.triangles.push({ a, b, c });
          seenLow.push([Math.min(...x), Math.min(...y)]);
          seenHigh.push([Math.max(...x), Math.max(...y)]);
        }
      }
      body.facesNear = boxTree(body.faces.map((face) => face.low), body.faces.map((face) => face.high));
      body.trianglesNear = boxTree(seenLow, seenHigh);
      if (body.faces.length > 0 && body.faces.every((face) => face.source.material === body.faces[0].source.material)) {
        body.material = body.faces[0].source.material ?? null;
      }
      return body;
    };

    // Whether the point is in the form: a ray from it crosses the faces an odd number of times. Null where none tells.
    const insideBody = (body, point) => {
      for (let axis = 0; axis < 3; axis++) {
        if (point[axis] < body.low[axis] || point[axis] > body.high[axis]) return false;
      }
      const x = dot(point, RIGHT);
      const y = dot(point, UP);
      for (const ray of RAYS) {
        let odd = false;
        let told = true;
        // Most triangles are nowhere near the first ray.
        const tried = ray === RAYS[0]
          ? body.trianglesNear((low, high) => !(x < low[0] - ASIDE || x > high[0] + ASIDE || y < low[1] - ASIDE
            || y > high[1] + ASIDE)).map((number) => body.triangles[number])
          : body.triangles;
        for (const triangle of tried) {
          const { a } = triangle;
          const e1 = vectorMinus(triangle.b, a);
          const e2 = vectorMinus(triangle.c, a);
          const p = vectorCross(ray, e2);
          const det = dot(e1, p);
          const from = vectorMinus(point, a);
          const size = Math.sqrt(dot(e1, e1) * dot(e2, e2));
          if (!(Math.abs(det) > 1e-12 * size)) {
            const n = vectorCross(e1, e2);
            // A ray in the plane of a triangle crosses it nowhere or all along.
            if (Math.abs(dot(from, n)) <= SAME * Math.sqrt(dot(n, n))) { told = false; break; }
            continue;
          }
          const u = dot(from, p) / det;
          const q = vectorCross(from, e1);
          const v = dot(ray, q) / det;
          const t = dot(e2, q) / det;
          if (!(t > 0) || u < -ON_SIDE || v < -ON_SIDE || u + v > 1 + ON_SIDE) continue;
          if (u <= ON_SIDE || v <= ON_SIDE || u + v >= 1 - ON_SIDE) { told = false; break; }
          odd = !odd;
        }
        if (told) return odd;
      }
      return null;
    };

    // The material the solids that hold the point are of; null where they are of more than one, or a side cannot be told.
    // Whether a void that cuts the solid is there; null where that cannot be told.
    const cutAway = (bodies, solid, there) => {
      for (let hole = 0; hole < bodies.length; hole++) {
        if (!bodies[hole].isVoid || solid.sparedBy?.has(hole)) continue;
        const cut = there(hole);
        if (cut !== false) return cut;
      }
      return false;
    };
    const materialAt = (bodies, point) => {
      let material = null;
      const partly = bodies.some((body) => body.sparedBy !== undefined);
      for (const body of bodies) {
        if (body.isVoid) continue;
        const inside = insideBody(body, point);
        if (inside === null) return null;
        if (!inside) continue;
        // Where some void cuts not every solid, one that holds the point may be cut away there while another is not.
        if (partly) {
          const gone = cutAway(bodies, body, (hole) => insideBody(bodies[hole], point));
          if (gone === null) return null;
          if (gone) continue;
        }
        if (body.material === null || (material !== null && material !== body.material)) return null;
        material = body.material;
      }
      return material;
    };

    // 1 where the shape is behind the point of the face and not before it, so the piece looks as the face does; -1 the other
    // way round; 0 where the shape is on both sides or on neither; null where a side cannot be told.
    const facing = (bodies, own, face, point, aside) => {
      const behind = [0, 1, 2].map((axis) => point[axis] - aside * face.normal[axis]);
      const before = [0, 1, 2].map((axis) => point[axis] + aside * face.normal[axis]);
      const inBehind = [];
      const inBefore = [];
      for (let other = 0; other < bodies.length; other++) {
        // The form of the face is behind it and not before it.
        const first = other === own ? true : insideBody(bodies[other], behind);
        const second = other === own ? false : insideBody(bodies[other], before);
        if (first === null || second === null) return null;
        inBehind.push(first);
        inBefore.push(second);
      }
      const holds = (inside) => bodies.some((solid, number) => inside[number] && !solid.isVoid
        && cutAway(bodies, solid, (hole) => inside[hole]) === false);
      const back = holds(inBehind);
      const front = holds(inBefore);
      return back === front ? 0 : back ? 1 : -1;
    };

    // Adds to the segments where the other face crosses the plane of the face, or its sides where it lies in that plane;
    // true for a face that lies in it. A segment is two points { flat, space }.
    const cutBy = (face, other, segments) => {
      const heights = other.loops.map((ring) => ring.map((point) => dot(vectorMinus(point, face.origin), face.normal)));
      const on = (point) => ({ flat: project(face, point), space: point });
      if (heights.every((ring) => ring.every((height) => Math.abs(height) <= SAME))) {
        for (const ring of other.loops) {
          for (let i = 0; i < ring.length; i++) segments.push([on(ring[i]), on(ring[(i + 1) % ring.length])]);
        }
        return true;
      }
      const crossings = [];
      for (let ring = 0; ring < other.loops.length; ring++) {
        const loop = other.loops[ring];
        for (let i = 0; i < loop.length; i++) {
          const next = (i + 1) % loop.length;
          const a = loop[i];
          const b = loop[next];
          const from = heights[ring][i];
          const to = heights[ring][next];
          if (Math.abs(from) <= SAME) crossings.push(a);
          else if ((from > SAME && to < -SAME) || (from < -SAME && to > SAME)) {
            const t = from / (from - to);
            crossings.push([a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]), a[2] + t * (b[2] - a[2])]);
          }
        }
      }
      if (crossings.length < 2) return false;
      const line = vectorCross(face.normal, other.normal);
      const ordered = crossings.slice().sort((a, b) => dot(a, line) - dot(b, line));
      for (let i = 0; i + 1 < ordered.length; i++) {
        const a = ordered[i];
        const b = ordered[i + 1];
        if (apart(project(face, a), project(face, b)) <= SAME) continue;
        const middle = project(other, [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2]);
        if (insideLoops(middle, other.flat)
          || other.flat.some((ring) => ring.some((corner, k) => fromSide(middle, corner, ring[(k + 1) % ring.length]) <= SAME))) {
          segments.push([on(a), on(b)]);
        }
      }
      return false;
    };

    // How far along from p to q the line through a and b is crossed; null unless p and q are clear of it, one on either side.
    const across = (a, b, p, q) => {
      const dx = b[0] - a[0];
      const dy = b[1] - a[1];
      const length = Math.sqrt(dx * dx + dy * dy);
      if (!(length > 0)) return null;
      const from = (dx * (p[1] - a[1]) - dy * (p[0] - a[0])) / length;
      const to = (dx * (q[1] - a[1]) - dy * (q[0] - a[0])) / length;
      return (from > SAME && to < -SAME) || (from < -SAME && to > SAME) ? from / (from - to) : null;
    };

    // An end of one segment on the other cuts the other there.
    const endOn = (segment, cuts, end) => {
      const p = segment[0].flat;
      const q = segment[1].flat;
      const dx = q[0] - p[0];
      const dy = q[1] - p[1];
      const length = dx * dx + dy * dy;
      if (!(length > 0)) return;
      const t = ((end.flat[0] - p[0]) * dx + (end.flat[1] - p[1]) * dy) / length;
      if (t > 0 && t < 1 && apart(end.flat, [p[0] + t * dx, p[1] + t * dy]) <= SAME) cuts.push([t, end]);
    };

    const meet = (first, firstCuts, second, secondCuts) => {
      const [a, b, c, d] = [first[0].flat, first[1].flat, second[0].flat, second[1].flat];
      if (Math.max(a[0], b[0]) < Math.min(c[0], d[0]) - SAME || Math.max(c[0], d[0]) < Math.min(a[0], b[0]) - SAME
        || Math.max(a[1], b[1]) < Math.min(c[1], d[1]) - SAME || Math.max(c[1], d[1]) < Math.min(a[1], b[1]) - SAME) return;
      endOn(first, firstCuts, second[0]);
      endOn(first, firstCuts, second[1]);
      endOn(second, secondCuts, first[0]);
      endOn(second, secondCuts, first[1]);
      // They cross where the ends of each are clear of the line of the other, one on either side. Sides that lie along one
      // another cross nowhere, whatever the last digits of their coordinates say: their ends alone cut them.
      const s = across(c, d, a, b);
      if (s === null) return;
      const r = across(a, b, c, d);
      if (r === null) return;
      const from = first[0].space;
      const to = first[1].space;
      const met = {
        flat: [a[0] + s * (b[0] - a[0]), a[1] + s * (b[1] - a[1])],
        space: [from[0] + s * (to[0] - from[0]), from[1] + s * (to[1] - from[1]), from[2] + s * (to[2] - from[2])],
      };
      firstCuts.push([s, met]);
      secondCuts.push([r, met]);
    };

    // The pieces that segments of a plane part it into: their corners, and the loops around them.
    const arrange = (segments) => {
      const points = [];
      const cells = new Map();
      let next = []; // the neighbours of each corner, counter-clockwise
      const cuts = segments.map((segment) => [[0, segment[0]], [1, segment[1]]]);
      for (let i = 0; i < segments.length; i++) {
        for (let j = i + 1; j < segments.length; j++) meet(segments[i], cuts[i], segments[j], cuts[j]);
      }
      const CELL = 4 * SAME;
      const cornerOf = (point) => {
        const x = Math.floor(point.flat[0] / CELL);
        const y = Math.floor(point.flat[1] / CELL);
        for (let i = x - 1; i <= x + 1; i++) {
          for (let j = y - 1; j <= y + 1; j++) {
            for (const corner of cells.get(`${i} ${j}`) ?? []) {
              if (apart(points[corner].flat, point.flat) <= SAME) return corner;
            }
          }
        }
        const name = `${x} ${y}`;
        if (!cells.has(name)) cells.set(name, []);
        cells.get(name).push(points.length);
        points.push(point);
        next.push([]);
        return points.length - 1;
      };
      const sides = [];
      const known = new Set();
      for (const list of cuts) {
        const corners = list.slice().sort((a, b) => a[0] - b[0]).map((cut) => cornerOf(cut[1]));
        for (let i = 0; i + 1 < corners.length; i++) {
          const a = corners[i];
          const b = corners[i + 1];
          if (a === b) continue;
          const name = a < b ? `${a} ${b}` : `${b} ${a}`;
          if (known.has(name)) continue;
          known.add(name);
          sides.push([a, b]);
        }
      }
      for (const [a, b] of sides) {
        next[a].push(b);
        next[b].push(a);
      }
      // A side that ends nowhere bounds no piece.
      const loose = points.map((_, corner) => corner).filter((corner) => next[corner].length === 1);
      while (loose.length > 0) {
        const corner = loose.pop();
        if (next[corner].length !== 1) continue;
        const other = next[corner][0];
        next[corner] = [];
        next[other].splice(next[other].indexOf(corner), 1);
        if (next[other].length === 1) loose.push(other);
      }
      next = next.map((others, corner) => {
        const at = points[corner].flat;
        const angle = (other) => Math.atan2(points[other].flat[1] - at[1], points[other].flat[0] - at[0]);
        return others.slice().sort((a, b) => angle(a) - angle(b));
      });

      const flatOf = (loop) => loop.map((corner) => points[corner].flat);
      const areaOf = (loop) => signedArea(flatOf(loop));
      const sideName = (a, b) => a * points.length + b;
      const cycleOf = new Map();
      const cycles = [];
      for (let corner = 0; corner < points.length; corner++) {
        for (const other of next[corner]) {
          if (cycleOf.has(sideName(corner, other))) continue;
          const cycle = [];
          let a = corner;
          let b = other;
          while (!cycleOf.has(sideName(a, b))) {
            cycleOf.set(sideName(a, b), cycles.length);
            cycle.push(a);
            // The next side of the piece on the left: the first clockwise from the way back.
            [a, b] = [b, next[b][(next[b].indexOf(a) + next[b].length - 1) % next[b].length]];
          }
          cycles.push(cycle);
        }
      }
      // The corners that sides join; a hole is held by an outline of other sides than its own.
      const group = points.map(() => -1);
      for (let corner = 0; corner < points.length; corner++) {
        if (group[corner] >= 0) continue;
        const open = [corner];
        group[corner] = corner;
        while (open.length > 0) {
          for (const other of next[open.pop()]) {
            if (group[other] >= 0) continue;
            group[other] = corner;
            open.push(other);
          }
        }
      }
      // The piece each cycle bounds, by the cycle around it: itself for an outline, the outline that holds it for a hole,
      // -1 for the plane around everything.
      const areas = cycles.map(areaOf);
      const region = cycles.map((cycle, number) => {
        if (areas[number] > 0) return number;
        let held = -1;
        const corner = points[cycle[0]].flat;
        for (let outline = 0; outline < cycles.length; outline++) {
          if (areas[outline] > 0 && group[cycles[outline][0]] !== group[cycle[0]] && (held < 0 || areas[outline] < areas[held])
            && insideEvenOdd(corner, flatOf(cycles[outline]))) held = outline;
        }
        return held;
      });

      return {
        points, cycles, region, flatOf, areaOf,
        // The outline of the piece of a cycle and its holes.
        loopsOf: (outline) => [outline, ...cycles.map((_, cycle) => cycle).filter((cycle) => cycle !== outline && region[cycle] === outline)]
          .map((cycle) => flatOf(cycles[cycle])),
        // The pieces on the left and on the right of each side that lies along a segment, in its order.
        along: (from, to) => {
          const run = (corner) => (points[corner].flat[0] - from[0]) * (to[0] - from[0]) + (points[corner].flat[1] - from[1]) * (to[1] - from[1]);
          const on = points.map((_, corner) => corner).filter((corner) => fromSide(points[corner].flat, from, to) <= SAME)
            .sort((a, b) => run(a) - run(b));
          return on.flatMap((a) => next[a].filter((b) => on.includes(b) && run(b) > run(a))
            .map((b) => [region[cycleOf.get(sideName(a, b))], region[cycleOf.get(sideName(b, a))]]));
        },
        // The loops around the pieces of a kind, joined where they share a side.
        boundaries: (kind, number) => {
          const kept = (a, b) => {
            const around = region[cycleOf.get(sideName(a, b))];
            return around >= 0 && kind[around] === number;
          };
          const bounds = (a, b) => kept(a, b) && !kept(b, a);
          const used = new Set();
          const loops = [];
          for (let corner = 0; corner < points.length; corner++) {
            for (const other of next[corner]) {
              if (!bounds(corner, other) || used.has(sideName(corner, other))) continue;
              const loop = [];
              let a = corner;
              let b = other;
              while (!used.has(sideName(a, b))) {
                used.add(sideName(a, b));
                loop.push(a);
                const back = next[b].indexOf(a);
                const count = next[b].length;
                let step = 1;
                while (step < count && !bounds(b, next[b][(back + count - step) % count])) step++;
                [a, b] = [b, next[b][(back + count - step) % count]];
              }
              loops.push(loop);
            }
          }
          return loops;
        },
      };
    };

    const piece = (face, outline, holes, side, material) => {
      const ringOf = (corners) => {
        const ring = corners.map((point) => point.slice());
        if (side < 0) ring.reverse();
        return ring;
      };
      return {
        outer: ringOf(outline), inner: holes.length > 0 ? holes.map(ringOf) : null,
        normal: [side * face.normal[0], side * face.normal[1], side * face.normal[2]], material,
      };
    };

    // Adds the pieces of a kind as faces, those that share a side as one.
    const addKind = (graph, kind, number, face, side, material, result) => {
      const outlines = [];
      const holes = [];
      for (const loop of graph.boundaries(kind, number)) {
        const area = graph.areaOf(loop);
        if (area > 0) outlines.push({ corners: loop, area, holes: [] });
        else if (area < 0) holes.push(loop);
      }
      for (const hole of holes) {
        const a = graph.points[hole[0]].flat;
        const b = graph.points[hole[1]].flat;
        const middle = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
        let held = null;
        for (const outline of outlines) {
          if ((held === null || outline.area < held.area) && insideEvenOdd(middle, graph.flatOf(outline.corners))) held = outline;
        }
        if (held === null) return false;
        held.holes.push(hole.map((corner) => graph.points[corner].space));
      }
      for (const outline of outlines) {
        result.push(piece(face, outline.corners.map((corner) => graph.points[corner].space), outline.holes, side, material));
      }
      return true;
    };

    // The faces of a combination with the pieces a paint gives another material as faces of their own (FamilyCombine.Paint); null
    // where the lines of its splitters do not part the faces as they do in the saved state.
    const paintPieces = (faces, solids, paint, positions) => {
      const lines = paint.lines.map((line) => [line.from.map((at) => positions[at]), line.to.map((at) => positions[at])]);
      const level = lines[0][0][paint.axis];
      if (lines.some(([from, to], i) => !(Math.abs(from[paint.axis] - level) <= SAME) || !(Math.abs(to[paint.axis] - level) <= SAME)
        || !(paint.lines[i].way * (to[paint.lines[i].along] - from[paint.lines[i].along]) > SAME))) return null;
      const inPlane = (of) => read(of.filter((face) => face.normal[paint.axis] * paint.looks > 0
        && face.outer.every((point) => Math.abs(point[paint.axis] - level) <= SAME)), false).faces;
      const there = inPlane(faces);
      if (there.length === 0) return null;
      const on = (point) => ({ flat: project(there[0], point), space: point });
      const segments = there.flatMap((face) => face.loops).flatMap((ring) => ring.map((point, i) => [on(point), on(ring[(i + 1) % ring.length])]));
      const graph = arrange([...segments, ...lines.map(([from, to]) => [on(from), on(to)])]);
      const flatOf = (of) => of.map((face) => face.loops.map((ring) => ring.map((point) => on(point).flat)));
      const flat = flatOf(there);
      const pieces = new Map();
      const middles = new Map();
      for (let cycle = 0; cycle < graph.cycles.length; cycle++) {
        if (graph.region[cycle] !== cycle) continue;
        const loops = graph.loopsOf(cycle);
        const middle = inner(loops, (at) => (insideLoops(at, loops) ? 1 : 0));
        const held = middle === null ? -1 : flat.findIndex((face) => insideLoops(middle, face));
        if (held < 0) continue;
        pieces.set(cycle, [held]);
        middles.set(cycle, middle);
      }
      const runs = lines.map(([from, to], line) => {
        const met = [];
        for (const [left, right] of graph.along(on(from).flat, on(to).flat)) {
          if (left === right || met.some((sides) => sides[0] === left && sides[1] === right) || !pieces.has(left) || !pieces.has(right)
            || pieces.get(left)[0] !== pieces.get(right)[0]) continue;
          pieces.get(left).push(line, met.length, 0);
          pieces.get(right).push(line, met.length, 1);
          met.push([left, right]);
        }
        return met.length;
      });
      // Which face of the plane a piece is of does not tell the solid: one may be covered where another comes to light.
      const bounds = solids.map((solid) => flatOf(inPlane(solid)));
      for (const [piece, along] of pieces) along.push(bounds.findIndex((solid) => solid.some((face) => insideLoops(middles.get(piece), face))));
      const same = (first, second) => first.length === second.length && first.every((number, i) => number === second[i]);
      if (pieces.size !== paint.pieces || !same(runs, paint.runs)) return null;
      // Two lines that change places across a ring keep every count (FamilyCombine.Order).
      const order = paint.lines.flatMap((a) => paint.lines.filter((b) => b !== a).flatMap((b) => [b.from, b.to])
        .map((end) => positions[end[3 - paint.axis - a.along]] - positions[a.from[3 - paint.axis - a.along]]))
        .map((further) => (further > SAME ? 1 : further < -SAME ? -1 : 0));
      if (!same(order, paint.order)) return null;
      // A mark left out is of a piece the saved state does not have: every piece has to be as it was there (FamilySplitPaint.Whole).
      const kinds = (of) => [...of].map((along) => along.join(" ")).sort();
      if (paint.whole && !same(kinds(pieces.values()), kinds(paint.whole))) return null;
      const rest = paint.regions.length + 1;
      const kind = graph.cycles.map(() => 0);
      for (const [cycle, [face]] of pieces) kind[cycle] = rest + face;
      const painted = [];
      for (const [number, region] of paint.regions.entries()) {
        const only = [...pieces].filter(([, along]) => same(along, region.along));
        if (only.length !== 1) return null;
        kind[only[0][0]] = number + 1;
        painted.push(only[0][1][0]);
      }
      const result = [];
      for (const face of faces) {
        const number = there.findIndex((held) => held.source === face);
        if (!painted.includes(number)) {
          result.push(face);
          continue;
        }
        if (!addKind(graph, kind, rest + number, there[number], 1, face.material, result)) return null;
        for (let region = 0; region < painted.length; region++) {
          if (painted[region] === number && !addKind(graph, kind, region + 1, there[number], 1, paint.regions[region].material, result)) return null;
        }
      }
      return result;
    };

    const addPieces = (bodies, own, face, finely, result) => {
      const near = [];
      for (let other = 0; other < bodies.length; other++) {
        if (other === own || !overlap(face.low, face.high, bodies[other].low, bodies[other].high)) continue;
        for (const candidate of bodies[other].facesNear((low, high) => overlap(face.low, face.high, low, high))) {
          near.push([other, bodies[other].faces[candidate]]);
        }
      }
      // The material of a piece that looks to a side from a point of the face.
      // One that a void cuts away there gives none: a solid the void spares bounds the shape in the same plane.
      const partly = bodies.some((body) => body.sparedBy !== undefined);
      const materialOfPiece = (point, side, aside) => {
        const within = [0, 1, 2].map((axis) => point[axis] - side * aside * face.normal[axis]);
        return !bodies[own].isVoid && side > 0
          && (!partly || cutAway(bodies, bodies[own], (hole) => insideBody(bodies[hole], within)) === false)
          ? face.source.material : materialAt(bodies, within);
      };
      if (near.length === 0) {
        const middle = inner(face.flat);
        if (middle === null) return true;
        const at = inSpace(face, middle);
        const whole = facing(bodies, own, face, at, ASIDE);
        if (whole === null) return false;
        if (whole === 0) return true;
        const material = materialOfPiece(at, whole, ASIDE);
        if (material === null) return false;
        result.push(piece(face, face.loops[0], face.loops.slice(1), whole, material));
        return true;
      }

      const segments = [];
      for (let ring = 0; ring < face.loops.length; ring++) {
        const loop = face.loops[ring];
        for (let i = 0; i < loop.length; i++) {
          const next = (i + 1) % loop.length;
          segments.push([{ flat: face.flat[ring][i], space: loop[i] }, { flat: face.flat[ring][next], space: loop[next] }]);
        }
      }
      const coplanar = [];
      const offPlane = [];
      for (const [body, candidate] of near) {
        if (cutBy(face, candidate, segments)) coplanar.push([body, candidate]);
        else offPlane.push(candidate);
      }
      // A form may touch a face in a point, or along a line that parts no piece off it: asked there, the answer would be
      // that of the touch and not of the piece. So a piece is asked about at a point that no face off its plane comes to,
      // where one of the points tried is such; finely, else at the one farthest from them.
      const freeAt = (at) => {
        const point = inSpace(face, at);
        let free = 2 * ASIDE;
        for (const other of offPlane) {
          free = Math.min(free, gapTo(other, point));
          if (!(free > 0)) break;
        }
        return finely || free >= 2 * ASIDE ? free : 0;
      };

      const graph = arrange(segments);
      // Kept pieces of one kind, the way they look and their material, are one face again; a piece of no kind (0) is not kept.
      const kinds = [];
      const kind = graph.cycles.map(() => 0);
      for (let cycle = 0; cycle < graph.cycles.length; cycle++) {
        if (graph.region[cycle] !== cycle) continue;
        const loops = graph.loopsOf(cycle);
        // The triangles of a sliver may reach out of it, so a point is also looked up in the loops of the piece.
        const middle = inner(loops, (at) => (insideLoops(at, loops) ? freeAt(at) / (2 * ASIDE) : 0));
        if (middle === null || !insideLoops(middle, face.flat)) continue;
        const point = inSpace(face, middle);
        // Faces that lie in one another give a piece once: the form listed first does.
        if (coplanar.some(([body, held]) => body < own && insideLoops(project(held, point), held.flat))) continue;
        // The sides are asked about before the next face, unless that is so near that the two count as one.
        const free = freeAt(middle);
        const aside = free > 2 * SAME ? free / 2 : ASIDE;
        const side = facing(bodies, own, face, point, aside);
        if (side === null) return false;
        if (side === 0) continue;
        const material = materialOfPiece(point, side, aside);
        if (material === null) return false;
        let number = kinds.findIndex((held) => held.side === side && held.material === material);
        if (number < 0) number = kinds.push({ side, material }) - 1;
        kind[cycle] = number + 1;
      }
      for (let number = 1; number <= kinds.length; number++) {
        const { side, material } = kinds[number - 1];
        if (!addKind(graph, kind, number, face, side, material, result)) return false;
      }
      return true;
    };

    // The corners of the faces and, of the sides that none run back (cut at the corners that lie along them), how many times each
    // is run from its first corner, less the times it is run back.
    const sidesOf = (faces) => {
      const corners = [];
      const cells = new Map();
      const CELL = 4 * ASIDE;
      const cornerOf = (point) => {
        const x = Math.floor(point[0] / CELL);
        const y = Math.floor(point[1] / CELL);
        const z = Math.floor(point[2] / CELL);
        for (let i = x - 1; i <= x + 1; i++) {
          for (let j = y - 1; j <= y + 1; j++) {
            for (let k = z - 1; k <= z + 1; k++) {
              for (const corner of cells.get(`${i} ${j} ${k}`) ?? []) {
                const off = vectorMinus(corners[corner], point);
                if (dot(off, off) <= ASIDE * ASIDE) return corner;
              }
            }
          }
        }
        const name = `${x} ${y} ${z}`;
        if (!cells.has(name)) cells.set(name, []);
        cells.get(name).push(corners.length);
        corners.push(point);
        return corners.length - 1;
      };
      // How many times a side is run from its first corner, less the times it is run back.
      const run = (sides, a, b, times) => {
        if (a === b) return;
        const name = a < b ? `${a} ${b}` : `${b} ${a}`;
        let side = sides.get(name);
        if (side === undefined) sides.set(name, side = { a: Math.min(a, b), b: Math.max(a, b), times: 0 });
        side.times += a < b ? times : -times;
      };

      const sides = new Map();
      for (const face of faces) {
        for (const ring of [face.outer, ...(face.inner ?? [])]) {
          const numbers = ring.map(cornerOf);
          for (let i = 0; i < numbers.length; i++) run(sides, numbers[i], numbers[(i + 1) % numbers.length], 1);
        }
      }
      const left = [...sides.values()].filter((side) => side.times !== 0);
      if (left.length === 0) return { corners, cornerOf, open: [] };
      // A side may be run back by shorter ones: cut those left at the corners that lie along them.
      const ends = [...new Set(left.flatMap((side) => [side.a, side.b]))];
      const parts = new Map();
      for (const { a, b, times } of left) {
        const along = vectorMinus(corners[b], corners[a]);
        const length = dot(along, along);
        const between = [];
        for (const end of ends) {
          if (end === a || end === b) continue;
          const from = vectorMinus(corners[end], corners[a]);
          const t = dot(from, along) / length;
          if (!(t > 0 && t < 1)) continue;
          const off = [from[0] - t * along[0], from[1] - t * along[1], from[2] - t * along[2]];
          if (dot(off, off) <= ASIDE * ASIDE) between.push([t, end]);
        }
        let previous = a;
        for (const [, corner] of between.sort((first, second) => first[0] - second[0])) {
          run(parts, previous, corner, times);
          previous = corner;
        }
        run(parts, previous, b, times);
      }
      return { corners, cornerOf, open: [...parts.values()].filter((side) => side.times !== 0) };
    };

    // Whether every side of a face is run back by another: a shape that is not closed has lost a piece. Facets nearer another
    // form than its two sides are asked at are lost so, and not drawn.
    const closed = (faces) => sidesOf(faces).open.length === 0;

    // The faces with the corners of the sides left open that lie within WELD of one another made one, when that closes the shape;
    // null when it does not. A face left with fewer than three corners is gone.
    const welded = (faces) => {
      const { corners, cornerOf, open } = sidesOf(faces);
      if (open.length === 0) return null;
      const ends = [...new Set(open.flatMap((side) => [side.a, side.b]))].sort((first, second) => first - second);
      const root = new Map(ends.map((end) => [end, end]));
      const find = (end) => {
        while (root.get(end) !== end) {
          root.set(end, root.get(root.get(end)));
          end = root.get(end);
        }
        return end;
      };
      for (let i = 0; i < ends.length; i++) {
        for (let j = i + 1; j < ends.length; j++) {
          const apart = vectorMinus(corners[ends[i]], corners[ends[j]]);
          if (dot(apart, apart) <= WELD * WELD) root.set(find(ends[j]), find(ends[i]));
        }
      }
      if (ends.every((end) => find(end) === end)) return null;
      // The corner each corner is welded to: the first of those in reach of one another.
      const ringOf = (ring) => {
        const kept = [];
        for (const point of ring) {
          const corner = cornerOf(point);
          const welding = root.has(corner) ? find(corner) : corner;
          if (kept.length === 0 || kept[kept.length - 1].corner !== welding) {
            kept.push({ corner: welding, point: root.has(corner) ? corners[welding] : point });
          }
        }
        if (kept.length > 1 && kept[0].corner === kept[kept.length - 1].corner) kept.pop();
        return kept.length < 3 ? null : kept.map((item) => item.point.slice());
      };
      const result = [];
      for (const face of faces) {
        const outer = ringOf(face.outer);
        if (outer === null) continue;
        const holes = (face.inner ?? []).map(ringOf).filter((ring) => ring !== null);
        result.push({ outer, inner: holes.length > 0 ? holes : null, normal: face.normal, material: face.material });
      }
      return closed(result) ? result : null;
    };

    // Whether two faces of a shape look away from one another with next to nothing between them, or at one another with next to
    // nothing open.
    const hasSkin = (faces) => {
      const shape = read(faces, false);
      return shape.faces.some((face) => {
        const corners = face.flat.flat();
        const numbers = trianglesOf(face.flat);
        for (let i = 0; i < numbers.length; i += 3) {
          const [a, b, c] = [corners[numbers[i]], corners[numbers[i + 1]], corners[numbers[i + 2]]];
          const at = inSpace(face, [(a[0] + b[0] + c[0]) / 3, (a[1] + b[1] + c[1]) / 3]);
          const near = shape.facesNear((low, high) => [0, 1, 2].every((axis) => low[axis] <= at[axis] + SKIN && high[axis] >= at[axis] - SKIN));
          if (near.some((number) => {
            const other = shape.faces[number];
            return dot(face.normal, other.normal) < -0.999 && Math.abs(dot(vectorMinus(at, other.origin), other.normal)) <= SKIN
              && insideLoops(project(other, at), other.flat);
          })) return true;
        }
        return false;
      });
    };

    // The side of a blend between outlines that are not alike is a quad whose four corners lie in no plane: `read` would lay it in
    // one, off the corners the faces next to it share. It is two triangles along its shorter diagonal, each in a plane (Flat).
    const warped = (face) => {
      const c = face.outer;
      if (c.length !== 4 || (face.inner ?? []).length > 0) return false;
      const normal = vectorCross(vectorMinus(c[1], c[0]), vectorMinus(c[2], c[0]));
      const length = Math.sqrt(dot(normal, normal));
      return length > 0 && Math.abs(dot(vectorMinus(c[3], c[0]), normal)) / length > SKIN;
    };
    const flat = (faces) => {
      if (!faces.some(warped)) return faces;
      const result = [];
      for (const face of faces) {
        if (!warped(face)) {
          result.push(face);
          continue;
        }
        const c = face.outer;
        const diagonal = (a, b) => dot(vectorMinus(a, b), vectorMinus(a, b));
        const shorter = diagonal(c[2], c[0]) <= diagonal(c[3], c[1]) ? 0 : 1;
        // The two triangles along the diagonal from corner `at`; null when one has no area or looks away from the quad.
        const whole = newell(c.map((point) => vectorMinus(point, c[0])));
        const halves = (at) => {
          const pair = [[c[at], c[at + 1], c[at + 2]], [c[at], c[at + 2], c[(at + 3) % 4]]];
          return pair.every((corners) => {
            const n = newell(corners.map((point) => vectorMinus(point, corners[0])));
            return dot(n, n) > 0 && dot(n, whole) > 0;
          }) ? pair : null;
        };
        const pair = halves(shorter) ?? halves(1 - shorter);
        if (pair === null) {
          result.push(face);
          continue;
        }
        for (const corners of pair) {
          let normal = unit(newell(corners.map((point) => vectorMinus(point, corners[0]))));
          if (dot(normal, face.normal) < 0) normal = normal.map((component) => -component);
          result.push({ ...face, outer: corners.map((point) => point.slice()), inner: null, normal });
        }
      }
      return result;
    };

    // A void is not taken off the solids `spared` pairs with it, by their numbers in the two lists.
    const join = (solids, voids, spared = []) => {
      const bodies = [...solids.map((faces) => read(flat(faces), false)), ...voids.map((faces) => read(flat(faces), true))];
      for (const [solid, hole] of spared) (bodies[solid].sparedBy ??= new Set()).add(solids.length + hole);
      const pieces = (finely) => {
        const result = [];
        for (let own = 0; own < bodies.length; own++) {
          for (const face of bodies[own].faces) {
            if (!addPieces(bodies, own, face, finely, result)) return null;
          }
        }
        return result;
      };
      // Faces meant to be one lie up to the distance the sides are asked at apart, and the fine facets of rounds of one radius do
      // so where these meet. So nearer sides are told apart only where the shape is not closed otherwise, and a shape in which two
      // faces meant to be one were told apart is not taken.
      const plain = pieces(false);
      if (plain !== null && closed(plain)) return plain;
      const finer = pieces(true);
      if (finer !== null && closed(finer) && !hasSkin(finer)) return finer;
      // Where a piece thinner than the distance the sides are asked at is lost along a facet of a round, the pieces next to it
      // run to corners that differ by less than a wall can be thick: those corners are one.
      for (const open of [plain, finer]) {
        const sealed = open === null ? null : welded(open);
        if (sealed !== null && !hasSkin(sealed)) return sealed;
      }
      return null;
    };
    join.paint = (faces, solids, paints, positions) =>
      (paints ?? []).reduce((painted, paint) => (painted === null ? null : paintPieces(painted, solids, paint, positions)), faces);
    return join;
  })();

  // ---- Meshes (ElementMeshes.AppendFace and Triangulate).

  const appendFace = (face, target) => {
    const { outer } = face;
    if (outer.length < 3) return false;
    const rings = [outer, ...(face.inner ?? []).filter((ring) => ring.length >= 3)];
    if (!rings.every((ring) => ring.every((point) => Number.isFinite(point[0]) && Number.isFinite(point[1]) && Number.isFinite(point[2])))) {
      return false;
    }
    // The plane of the face: the Newell normal of its outer ring (relative to its first corner), turned to the side of the
    // face normal.
    const origin = outer[0];
    let nx = 0;
    let ny = 0;
    let nz = 0;
    for (let index = 0; index < outer.length; index++) {
      const a = outer[index];
      const b = outer[(index + 1) % outer.length];
      const ay = a[1] - origin[1];
      const az = a[2] - origin[2];
      const ax = a[0] - origin[0];
      const by = b[1] - origin[1];
      const bz = b[2] - origin[2];
      const bx = b[0] - origin[0];
      nx += (ay - by) * (az + bz);
      ny += (az - bz) * (ax + bx);
      nz += (ax - bx) * (ay + by);
    }
    const length = Math.sqrt(nx * nx + ny * ny + nz * nz);
    if (!(length > 0)) return true;
    nx /= length;
    ny /= length;
    nz /= length;
    if (nx * face.normal[0] + ny * face.normal[1] + nz * face.normal[2] < 0) {
      nx = -nx;
      ny = -ny;
      nz = -nz;
    }
    // In-plane axes u, v with u x v = n.
    let hx = 0;
    let hy = 0;
    let hz = 0;
    if (Math.abs(nx) <= Math.abs(ny) && Math.abs(nx) <= Math.abs(nz)) hx = 1;
    else if (Math.abs(ny) <= Math.abs(nz)) hy = 1;
    else hz = 1;
    let ux = hy * nz - hz * ny;
    let uy = hz * nx - hx * nz;
    let uz = hx * ny - hy * nx;
    const uLength = Math.sqrt(ux * ux + uy * uy + uz * uz);
    ux /= uLength;
    uy /= uLength;
    uz /= uLength;
    const vx = ny * uz - nz * uy;
    const vy = nz * ux - nx * uz;
    const vz = nx * uy - ny * ux;

    const points = [];
    const loops = [];
    let expected = 0;
    let outerArea = 0;
    for (let ringIndex = 0; ringIndex < rings.length; ringIndex++) {
      const projected = rings[ringIndex].map((point) => {
        const dx = point[0] - origin[0];
        const dy = point[1] - origin[1];
        const dz = point[2] - origin[2];
        return [dx * ux + dy * uy + dz * uz, dx * vx + dy * vy + dz * vz];
      });
      loops.push(projected.map((point) => points.push(point) - 1));
      const area = Math.abs(signedArea(projected));
      expected += ringIndex === 0 ? area : -area;
      if (ringIndex === 0) outerArea = area;
    }

    const rejected = new Set();
    const triangles = triangulateFace(points, loops, rejected);
    let covered = 0;
    if (triangles.length > 0) {
      const first = target.positions.length / 3;
      const remap = rejected.size === 0 ? null : [];
      for (let i = 0; i < rings.length; i++) {
        if (rejected.has(i)) continue;
        if (remap !== null) {
          const next = target.positions.length / 3 - first;
          loops[i].forEach((index, j) => remap[index] = next + j);
        }
        const ring = rings[i];
        for (const point of ring) {
          target.positions.push(point[0], point[1], point[2]);
          target.normals.push(nx, ny, nz);
        }
      }
      for (let i = 0; i < triangles.length; i += 3) {
        let a = triangles[i];
        let b = triangles[i + 1];
        let c = triangles[i + 2];
        const pa = points[a];
        const pb = points[b];
        const pc = points[c];
        const area = (pb[0] - pa[0]) * (pc[1] - pa[1]) - (pb[1] - pa[1]) * (pc[0] - pa[0]);
        covered += Math.abs(area) / 2;
        if (remap !== null) [a, b, c] = [remap[a], remap[b], remap[c]];
        // Counter-clockwise in (u, v) is counter-clockwise around n.
        if (area < 0) target.indices.push(first + a, first + c, first + b);
        else target.indices.push(first + a, first + b, first + c);
      }
    }
    // Without holes, more area than the outline is a fold of a polygon that is not quite planar, which still covers the face.
    const tolerance = 1e-6 * outerArea + 1e-12;
    return rejected.size === 0 && covered >= expected - tolerance && (rings.length === 1 || covered <= expected + tolerance);
  };

  // One mesh for each material in the order the materials first appear, in the units of the page; null when a face fails.
  const meshesOf = (faces, materialOf, scale) => {
    const builders = new Map();
    let failed = false;
    for (const face of faces) {
      const material = materialOf(face);
      let builder = builders.get(material);
      if (builder === undefined) builders.set(material, builder = { material, positions: [], normals: [], indices: [] });
      if (!appendFace(face, builder)) failed = true;
    }
    if (failed) return null;
    return [...builders.values()].filter((builder) => builder.indices.length > 0).map((builder) => ({
      material: builder.material,
      positions: Float64Array.from(builder.positions, (value) => value * scale),
      normals: Float64Array.from(builder.normals),
      indices: Uint32Array.from(builder.indices),
    }));
  };

  // ---- A type of the family (ElementMeshes.ComputeShape).

  const mapOf = (object) => new Map(Object.entries(object).map(([key, value]) => [Number(key), value]));

  // The triangles of an instance taken from the file: gzip-compressed double precision positions, single precision normals,
  // then the indices as differences from the preceding index.
  const readMesh = async ({ material, vertices, triangles }) => {
    const text = atob(triangles);
    const packed = new Uint8Array(text.length);
    for (let i = 0; i < text.length; i++) packed[i] = text.charCodeAt(i);
    const buffer = await new Response(new Blob([packed]).stream().pipeThrough(new DecompressionStream('gzip'))).arrayBuffer();
    const indices = new Uint32Array(buffer, vertices * 36);
    for (let i = 1; i < indices.length; i++) indices[i] += indices[i - 1];
    return {
      material,
      positions: new Float64Array(buffer, 0, vertices * 3),
      normals: Float64Array.from(new Float32Array(buffer, vertices * 24, vertices * 3)),
      indices,
    };
  };

  // The faces of an imported drawing, packed by FamilyTypeProgram.PackedImports. Older data stores a material instead of -1.
  const readImports = async (text) => {
    const packed = Uint8Array.from(atob(text), (character) => character.charCodeAt(0));
    const buffer = await new Response(new Blob([packed]).stream().pipeThrough(new DecompressionStream('gzip'))).arrayBuffer();
    const view = new DataView(buffer);
    let at = 0;
    const int = () => { const value = view.getInt32(at, true); at += 4; return value; };
    const double = () => { const value = view.getFloat64(at, true); at += 8; return value; };
    const faces = [];
    for (let count = int(); count > 0; count--) {
      const [form, number, material] = [int(), int(), int()];
      const normal = [double(), double(), double()];
      const rings = [];
      for (let n = int(); n > 0; n--) {
        const ring = [];
        for (let corners = int(); corners > 0; corners--) ring.push([double(), double(), double()]);
        rings.push(ring);
      }
      // ImportKey uses Side, the face number as the loop, and no segment.
      faces.push({ form, key: `${form} 2 ${number} -1`, material: material === -1 ? undefined : material,
        normal, outer: rings[0], inner: rings.length > 1 ? rings.slice(1) : null });
    }
    return faces;
  };

  // The program of one shape of the family: the model computes each type, or the shape the file stores (data.stored) does.
  const programOf = async (data) => {
    const { facets, scale } = data;
    // Data written before there were sweeps has no list of them, for the family or for one loaded into it.
    const withSweeps = (written) => ({ ...written, sweeps: written.sweeps ?? [] });
    const model = withSweeps(data.model);
    const shapes = data.shapes.map(withSweeps);
    // The faces an imported drawing stores, unpacked once, before the first type.
    for (const shape of shapes) if (shape.imports !== undefined) shape.importFaces = await readImports(shape.imports);
    const materials = new Set(data.materials);
    const extrusions = new Map(model.extrusions.map((extrusion) => [extrusion.id, extrusion]));
    const sweeps = new Map(model.sweeps.map((sweep) => [sweep.id, sweep]));
    const placements = new Map(model.placements.map((placement) => [placement.id, placement]));
    // The forms that instances of loaded families cut, by the elements of those instances.
    const cutForms = model.cutForms ?? {};
    // Data written before there were cuts names no voids.
    const withVoids = new Set((model.combinations ?? []).filter((combination) => combination.voids?.length > 0).map((combination) => combination.id));
    // Unpacked once, before the first type.
    const carried = new Map(await Promise.all(Object.entries(data.nested)
      .filter(([, instance]) => instance.meshes)
      .map(async ([id, instance]) => [Number(id), await Promise.all(instance.meshes.map(readMesh))])));

    // What follows the voids of the cutters a type shows: the members of an array that the type gives beyond those the file stores, and
    // the size of the voids (FamilyCutForms.VoidsOf). The cutters are those of the form, each solved or not shown; where one is solved,
    // `solved` has its positions, its origin and the numbers it was given.
    const finishVoids = (form, cutters, values, solved, voids, placeVoids) => {
      const no = (detail) => refusal('unsupported-construct', detail);
      const seen = new Set();
      for (const { placement } of cutters) {
        const array = placement.array;
        if (array?.id === undefined || seen.has(array.id)) continue;
        seen.add(array.id);
        // Checked before any member is placed: a count is a resource a type gives.
        const count = values.get(array.count);
        if (!Number.isInteger(count) || count < 0 || count > 2147483647 || count <= array.stored) continue;
        if (array.held || array.stored < 2 || count > MAX_ADDED_ARRAY) return no(`count of array ${array.id}`);
        const members = cutters.filter((cutter) => cutter.placement.array?.id === array.id)
          .sort((a, b) => a.placement.array.index - b.placement.array.index);
        if (members.length !== array.stored || !members.every((member, at) => member.placement.array.index === at))
          return no(`members of array ${array.id}`);
        // The members stand alike: the same loaded family, the same stand, and the same numbers given to it.
        const [first, second] = members;
        const alike = members.every((member) => {
          const one = solved.get(member.id);
          const other = solved.get(first.id);
          return one !== undefined && member.shape === first.shape
            && member.placement.basis.every((vector, i) => vector.every((component, j) => component === first.placement.basis[i][j]))
            && Object.keys(one.values).length === Object.keys(other.values).length
            && Object.entries(one.values).every(([key, value]) => Object.hasOwn(other.values, key) && other.values[key] === value);
        });
        if (!alike) return no(`members of array ${array.id} differ`);
        const [start, next] = [solved.get(first.id).origin, solved.get(second.id).origin];
        for (let index = array.stored; index < count; index++)
          placeVoids(second, solved.get(second.id).positions, start.map((origin, axis) => origin + index * (next[axis] - origin)));
      }
      // Checked before the voids are joined: a size the join cannot be waited for is a resource a type gives, as a count is.
      if (!voids.every((placed) => placed.every((face) => face.outer.every((corner) => corner.every((coordinate) => Math.abs(coordinate) <= MAX_VOID_EXTENT)))))
        return no(`size of the voids that cut element ${form}`);
      return { voids };
    };

    // The voids that cut a form in a type, placed, one list of faces for each; or why they are not known (FamilyCutForms.VoidsOf).
    // A member of an array beyond the count the type gives cuts nothing; one beyond the members the file stores stands along the
    // line of the first two.
    const voidsOf = (form, ids, type, values, positions) => {
      const no = (detail) => refusal('unsupported-construct', detail);
      const cutters = [];
      for (const id of ids) {
        const placement = placements.get(id);
        const shape = data.nested[id]?.shape;
        if (placement === undefined || shape === undefined || shapes[shape].voids === undefined) return no(`cutter ${id} of element ${form}`);
        cutters.push({ id, placement, shape });
      }
      const solved = new Map();
      const voids = [];
      const placeVoids = (cutter, positionsOf, origin) => {
        for (const own of shapes[cutter.shape].voids) {
          voids.push(placedFaces({ extrusions: [own], revolutions: [], sweeps: [] }, positionsOf, origin, cutter.placement, facets, true));
        }
      };
      for (const cutter of cutters) {
        if (!placementShown(cutter.placement, values)) continue;
        const given = type.nested[cutter.id];
        if (given.refusal) return { refusal: given.refusal };
        const own = mapOf(given.values);
        // What the planes of the host hold stretches it, as it does an instance that is drawn (FamilyNested.Solve).
        if (cutter.placement.flex !== undefined)
          own.set(cutter.placement.flex.parameter, own.get(cutter.placement.flex.parameter) + positions[cutter.placement.flex.variable]);
        const shape = shownOf(shapes[cutter.shape], own);
        const found = solveLoaded(shape, own);
        if (found.refusal) return found;
        // The voids are no shown forms of the loaded family, so the check of its forms does not see them.
        const wrong = check(shape, found.positions, own) ?? check({ ...shape, extrusions: shapes[cutter.shape].voids }, found.positions, own);
        if (wrong !== null) return wrong;
        const origin = cutter.placement.origin.map((variable) => positions[variable]);
        solved.set(cutter.id, { positions: found.positions, origin, values: given.values });
        placeVoids(cutter, found.positions, origin);
      }
      return finishVoids(form, cutters, values, solved, voids, placeVoids);
    };

    // A parameter that chooses the type of an instance may give it another loaded family in a type.
    const chosenBy = (stored, given) => given.shape === undefined && given.variant === undefined ? stored : {
      ...stored,
      shape: given.shape ?? stored.shape,
      faces: given.variant === undefined ? stored.faces : data.variantFaces[given.variant],
    };

    // An instance of a loaded family solved for what a type gives it, and the instances inside it for what that family gives them
    // (FamilyNested.Solve): all are solved before any is drawn, so the first refusal is the same as in C#.
    const solveInstance = (instance, given, origin, placement, hostPositions) => {
      const own = mapOf(given.values);
      // What the planes of the host hold stretches it: the number it is given changes by what the relations of the host need.
      if (placement.flex !== undefined) own.set(placement.flex.parameter, own.get(placement.flex.parameter) + hostPositions[placement.flex.variable]);
      const whole = shapes[instance.shape];
      const shape = shownOf(whole, own);
      const solved = solveLoaded(shape, own);
      if (solved.refusal) return solved;
      const wrong = check(shape, solved.positions, own);
      if (wrong !== null) return wrong;
      const inside = [];
      // The placements of a family that holds imported drawings or free forms alone are those, not instances.
      for (const placed of whole.imports === undefined ? whole.placements : []) {
        if (!placementShown(placed, own) || whole.taken?.some((kept) => kept.id === placed.id)) continue;
        const stored = instance.inner?.[placed.id];
        const innerGiven = given.inner?.[placed.id];
        if (stored === undefined || innerGiven === undefined)
          return refusal('unsupported-construct', `instance ${placed.id} of nested family ${whole.owner}`);
        if (innerGiven.refusal) return { refusal: innerGiven.refusal };
        const within = chosenBy(stored, innerGiven);
        const found = solveInstance(within, innerGiven, placed.origin.map((variable) => solved.positions[variable]), placed, solved.positions);
        if (found.refusal) return found;
        inside.push(found);
      }
      return { instance, own, shape, solved, origin, placement, inside, given };
    };

    // The voids of the instances inside a loaded family that cut one of its forms, in the frame of that family (FamilyCutForms.VoidsOf
    // for an instance of a loaded family): the cutters the numbers of the family show, each solved by solveInstance.
    const innerVoidsOf = (form, ids, one) => {
      const whole = shapes[one.instance.shape];
      const cutters = [];
      for (const id of ids) {
        const placement = whole.placements.find((placed) => placed.id === id);
        const shape = one.instance.inner?.[id]?.shape;
        if (placement === undefined || shape === undefined || shapes[shape].voids === undefined)
          return refusal('unsupported-construct', `cutter ${id} of element ${form}`);
        cutters.push({ id, placement, shape });
      }
      const solved = new Map();
      const voids = [];
      const placeVoids = (cutter, positionsOf, origin) => {
        for (const own of shapes[cutter.shape].voids) {
          voids.push(placedFaces({ extrusions: [own], revolutions: [], sweeps: [] }, positionsOf, origin, cutter.placement, facets, true));
        }
      };
      for (const cutter of cutters) {
        if (!placementShown(cutter.placement, one.own)) continue;
        const inside = one.inside.find((item) => item.placement.id === cutter.id);
        if (inside === undefined) return refusal('unsupported-construct', `cutter ${cutter.id} of element ${form}`);
        // The voids are no shown forms of the loaded family, so the check of its forms does not see them.
        const wrong = check({ ...inside.shape, extrusions: shapes[cutter.shape].voids }, inside.solved.positions, inside.own);
        if (wrong !== null) return wrong;
        solved.set(cutter.id, { positions: inside.solved.positions, origin: inside.origin, values: inside.given.values });
        placeVoids(cutter, inside.solved.positions, inside.origin);
      }
      return finishVoids(form, cutters, one.own, solved, voids, placeVoids);
    };

    // The faces an instance draws, each with its material (ElementMeshes.DrawnInstance): its forms, the combinations joined, and the
    // instances inside it drawn the same way and placed where they stand; null where a face has no stored face or a join is not closed.
    const drawInstance = (drawing) => {
      const { instance, own, shape, solved, origin, placement, inside } = drawing;
      // The forms of a combination are joined, which takes every face looking out; a void has no style, it only cuts.
      const drawn = new Set([...shape.extrusions, ...shape.revolutions, ...shape.sweeps].map((form) => form.id));
      const joining = (shape.combinations ?? []).filter((combination) => combination.members.every((member) => drawn.has(member)));
      const cutters = new Set((shape.combinations ?? []).flatMap((combination) => combination.voids ?? []));
      const faces = placedFaces(shape, solved.positions, origin, placement, facets, joining.length > 0);
      // Only imports from older data already have a material.
      if (faces.some((face) => !cutters.has(face.form) && face.material === undefined && instance.faces[face.key] === undefined)) return null;
      // A face whose material a parameter of the loaded family gives names it, with what the face has without one.
      const finished = (face) => {
        const entry = instance.faces[face.key];
        if (!Array.isArray(entry)) return entry;
        const material = Math.trunc(own.get(entry[0]));
        return material > 0 && materials.has(material) ? material : entry[1];
      };
      for (const face of faces) if (!cutters.has(face.form) && face.material === undefined) face.material = finished(face);
      // A combination is its solids less its voids; the forms it does not hold are drawn as they are, and a void only cuts.
      const held = new Set(joining.flatMap((combination) => combination.members));
      const cut = [...joining.flatMap((combination) => joinForms(
        combination.members.filter((member) => !combination.voids.includes(member))
          .map((member) => faces.filter((face) => face.form === member)),
        combination.voids.map((member) => faces.filter((face) => face.form === member)), sparedOf(combination))),
      ...faces.filter((face) => !held.has(face.form) && !cutters.has(face.form))];
      if (cut.includes(null)) return null;
      const { direction, ring } = placerOf(placement, origin);
      // A form the instances inside it cut is drawn whole above, and cut here, less the voids of the instances its numbers show.
      for (const [form, ids] of Object.entries(shapes[instance.shape].cutForms ?? {})) {
        if (!drawn.has(Number(form))) continue;
        // shortcut: a form cut by instances in a family that also joins forms is not drawn; upgrade when one is met.
        if (joining.length > 0) return null;
        const voids = innerVoidsOf(Number(form), ids, drawing);
        if (voids.refusal) return null;
        const plate = cut.filter((face) => face.form === Number(form));
        const placedVoids = voids.voids.map((own) => own.map((face) => ({
          ...face, outer: ring(face.outer), inner: face.inner === null ? null : face.inner.map(ring), normal: direction(face.normal),
        })));
        const joined = joinForms([plate], placedVoids);
        if (joined === null || joined.length === 0) return null;
        for (let at = cut.length - 1; at >= 0; at--) if (cut[at].form === Number(form)) cut.splice(at, 1);
        cut.push(...joined);
      }
      for (const one of inside) {
        const within = drawInstance(one);
        if (within === null) return null;
        for (const face of within) {
          cut.push({
            ...face, outer: ring(face.outer), inner: face.inner === null ? null : face.inner.map(ring), normal: direction(face.normal),
          });
        }
      }
      // The instances inside it taken from its document stand where the positions of the family put them.
      const whole = shapes[instance.shape];
      for (const kept of whole.taken ?? []) {
        const placed = whole.placements.find((item) => item.id === kept.id);
        if (!placementShown(placed, own)) continue;
        if (kept.finish !== null && !own.has(kept.finish)) return null;
        const chosen = kept.finish === null ? 0 : Math.trunc(own.get(kept.finish));
        const by = placed.origin.map((variable) => solved.positions[variable] - whole.stored[variable]);
        const shift = (corners) => ring(corners.map((corner) => corner.map((value, axis) => value + by[axis])));
        for (const face of kept.faces) {
          cut.push({
            material: chosen > 0 && materials.has(chosen) ? chosen : face.material,
            outer: shift(face.outer), inner: face.inner === null ? null : face.inner.map(shift), normal: direction(face.normal),
          });
        }
      }
      return cut;
    };

    const solveType = (values) => {
      for (const { visibility } of [...model.extrusions, ...model.revolutions, ...model.sweeps, ...model.placements]) {
        if (visibility !== null && !values.has(visibility)) return refusal('underdetermined', visibility);
      }
      for (const form of model.kept ?? []) {
        for (const [parameter] of form.held) if (!values.has(parameter)) return refusal('underdetermined', parameter);
      }
      for (const parameter of Object.values(model.cuts ?? {})) if (!values.has(parameter)) return refusal('underdetermined', parameter);
      const shown = shownOf(model, values);
      for (const { material } of [...shown.extrusions, ...shown.revolutions, ...shown.sweeps]) {
        if (material !== null && !values.has(material)) return refusal('underdetermined', material);
      }
      const solution = solve(shown, values, true);
      if (solution.refusal) return solution;
      return { shown, positions: solution.positions };
    };
    // ElementMeshes.AddMembers: the members a type gives an array of drawn instances beyond those the file stores, each the second
    // one moved on by the step between the first two. The stored members must draw alike, one step apart.
    const addMembers = (values, elements) => {
      const arrays = new Map();
      for (const placement of model.placements) {
        const array = placement.array;
        // Older programs only wrote an array id for cutters and did not write the flag.
        if (array?.id === undefined || array.cutter !== false) continue;
        if (!arrays.has(array.id)) arrays.set(array.id, []);
        arrays.get(array.id).push(placement);
      }
      for (const [id, placed] of arrays) {
        const { count: parameter, stored } = placed[0].array;
        const count = values.get(parameter);
        if (!(count > stored) || placed.every(({ visibility }) => visibility !== null && values.get(visibility) === 0)) continue;
        const members = placed.sort((a, b) => a.array.index - b.array.index)
          .map((placement) => elements.find((element) => element.id === placement.id));
        if (members.length !== stored || members.includes(undefined)) return refusal('unsupported-construct', `members of array ${id}`);
        const [first, second] = members.map((element) => element.meshes);
        const differ = () => refusal('unsupported-construct', `members of array ${id} differ`);
        if (first.length === 0 || second.length === 0) return differ();
        const step = [0, 1, 2].map((axis) => second[0].positions[axis] - first[0].positions[axis]);
        const alike = members.every(({ meshes }, index) => meshes.length === first.length && meshes.every((mesh, at) => {
          const one = first[at];
          return mesh.material === one.material && mesh.indices.length === one.indices.length
            && mesh.indices.every((value, i) => value === one.indices[i]) && mesh.positions.length === one.positions.length
            && mesh.positions.every((value, i) => Math.abs(one.positions[i] + index * step[i % 3] - value) <= TOLERANCE * scale);
        }));
        if (!alike) return differ();
        const own = [...second];
        for (let index = stored; index < count; index++) {
          for (const mesh of own) {
            members[1].meshes = [...members[1].meshes,
              { ...mesh, positions: Float64Array.from(mesh.positions, (value, i) => value + step[i % 3] * (index - 1)) }];
          }
        }
      }
      return null;
    };
    let measurementBaseline;
    const compute = (index) => {
      const type = data.types[index];
      if (type === undefined) throw new RangeError(`The family has no type ${index}.`);
      // A type that moves a plane of an instance or the profile of a sweep the model holds where the saved type has it, as C#
      // finds.
      if (type.refusal) return { refusal: type.refusal };
      const values = mapOf(type.values);
      const solution = solveType(values);
      if (solution.refusal) return solution;
      const { shown, positions } = solution;
      // The combinations without the voids this type lets cut nothing with.
      const combinations = new Map(shown.combinations.map((combination) => [combination.id, combination]));
      const revolutions = new Map(shown.revolutions.map((revolution) => [revolution.id, revolution]));
      // A form kept as the file stores it is drawn so only where none of its places has moved and its parameters are as saved.
      for (const form of shown.kept ?? []) {
        if (!form.variables.every((variable) => Math.abs(positions[variable] - shown.stored[variable]) <= 1e-6)
          || !form.held.every(([parameter, saved]) => values.get(parameter) === saved)) return refusal(form.code, form.detail);
      }
      // Compare with this solver's reconstruction of the saved witnesses, not the rounded coordinates from the file.
      for (const places of shown.measured ?? []) {
        measurementBaseline ??= data.measurementInputs === undefined ? shown.stored
          : solveType(mapOf(data.measurementInputs)).positions ?? [];
        if (!places.variables.every((variable) => Math.abs(measurementBaseline[variable] - shown.stored[variable]) <= TOLERANCE
          && positions[variable] === measurementBaseline[variable])) {
          return refusal(places.code, places.detail);
        }
      }
      const degenerate = check(shown, positions, values);
      if (degenerate !== null) return degenerate;

      const shownIds = new Set([...shown.extrusions, ...shown.revolutions, ...shown.sweeps].map((form) => form.id));
      for (const id of Object.keys(shown.frozen ?? {})) shownIds.add(Number(id));
      const elements = [];
      for (const id of data.elements) {
        const instance = data.nested[id];
        if (instance !== undefined) {
          // An instance of a family loaded into this one: the faces of that family, solved for what this type gives it.
          const placement = placements.get(id);
          if (!placementShown(placement, values)) {
            elements.push({ id, meshes: [] });
            continue;
          }
          // An instance on a cap of a revolution whose angle a parameter gives turns with the angle this type gives it.
          let stood = placement;
          let standAt = placement.origin.map((variable) => positions[variable]);
          if (placement.turn !== undefined) {
            const turned = turnedBasis(placement, values, positions, model.stored);
            if (turned.refusal) return turned;
            stood = { ...placement, basis: turned.basis };
            // An instance off the axis stands where the turn takes it.
            if (turned.origin !== undefined) standAt = turned.origin;
          }
          if (placement.spin !== undefined) {
            const spun = spunBasis(placement, values);
            if (spun.refusal) return spun;
            stood = { ...stood, basis: spun.basis };
          }
          // So does one that stands along a leg whose angle a label gives.
          if (placement.leg !== undefined) {
            const turned = legBasis(stood, values);
            if (turned.refusal) return turned;
            stood = { ...stood, basis: turned.basis };
          }
          const given = type.nested[id];
          if (given.refusal) return { refusal: given.refusal };
          if (instance.meshes !== undefined) {
            // An instance taken as the file stores it: the same shape, moved to where this type has the instance.
            const finish = instance.material;
            if (finish !== undefined && !values.has(finish)) return refusal('underdetermined', finish);
            if (instance.meshes === null) return refusal('degenerate-geometry', id);
            const moved = placement.origin.map((variable, axis) => (standAt[axis] - model.stored[variable]) * scale);
            // A stand that turned is a rotation about the origin of the instance: the stored shape turns with it, from the stand the
            // file stores to the stand of this type (ElementMeshes.Moved).
            const turn = rotationBetween(placement.basis, stood.basis);
            if (turn === null) return refusal('unsupported-construct', id);
            const from = placement.origin.map((variable) => model.stored[variable] * scale);
            const turned = (array, base, target) => Float64Array.from(array, (_, i) => {
              const at = i - (i % 3), row = 3 * (i % 3);
              return target[i % 3] + turn[row] * (array[at] - base[0]) + turn[row + 1] * (array[at + 1] - base[1])
                + turn[row + 2] * (array[at + 2] - base[2]);
            });
            elements.push({
              id,
              meshes: carried.get(id).map((mesh) => ({
                ...mesh,
                // What a mesh has without the material of the type, where that is none.
                material: finish !== undefined && materials.has(values.get(finish)) ? values.get(finish) : mesh.material,
                positions: turn.length === 0 ? Float64Array.from(mesh.positions, (value, i) => value + moved[i % 3])
                  : turned(mesh.positions, from, from.map((value, i) => value + moved[i])),
                normals: turn.length === 0 ? mesh.normals : turned(mesh.normals, [0, 0, 0], [0, 0, 0]),
              })),
            });
            continue;
          }
          const solved = solveInstance(chosenBy(instance, given), given, standAt, stood, positions);
          if (solved.refusal) return solved;
          const cut = drawInstance(solved);
          const meshes = cut === null ? null : meshesOf(cut, (face) => face.material, scale);
          if (meshes === null) return refusal('degenerate-geometry', id);
          elements.push({ id, meshes });
          continue;
        }
        // A form cut by instances of loaded families: whole, less the voids of the instances this type shows.
        if (cutForms[id] !== undefined && shownIds.has(id)) {
          // A sweep is cut with its end faces as they look out of it, as a sweep joined with voids is.
          const plate = extrusions.get(id) ?? sweeps.get(id);
          const whole = extrusions.has(id) ? extrusionFaces(plate, positions, facets, true) : sweepFaces({ ...plate, capsTurned: 0 }, positions, facets);
          for (const face of whole) {
            const stored = data.faces[id]?.[face.key];
            if (stored === undefined) return refusal('degenerate-geometry', id);
            const own = plate.material === null || stored[2] ? stored[0] : Math.trunc(values.get(plate.material) ?? 0);
            face.material = own > 0 && materials.has(own) ? own : stored[1];
          }
          const cut = voidsOf(id, cutForms[id], type, values, positions);
          if (cut.refusal) return cut;
          const faces = joinForms([whole], cut.voids);
          // Voids that leave nothing of the form are no shape Revit is known to give a type.
          if (faces === null || faces.length === 0) return refusal('degenerate-geometry', id);
          const meshes = meshesOf(faces, (face) => face.material, scale);
          if (meshes === null) return refusal('degenerate-geometry', id);
          elements.push({ id, meshes });
          continue;
        }
        // The members of a combination are hidden only with it, so one hidden member is a hidden combination.
        const combination = combinations.get(id);
        if (combination === undefined ? !shownIds.has(id) : !combination.members.every((part) => shownIds.has(part))) {
          elements.push({ id, meshes: [] });
          continue;
        }
        // Disabling the last void removes subtraction, not the union. Joining requires outward-facing member faces.
        const voids = combination?.voids ?? [];
        const join = combination !== undefined && withVoids.has(id);
        const shapeOf = (part, outward) => {
          // A member the file stores whole is those faces, whichever way it is asked for.
          if (model.frozen?.[part] !== undefined) return [null, model.frozen[part]];
          const extrusion = extrusions.get(part);
          if (extrusion !== undefined) return [extrusion, extrusionFaces(extrusion, positions, facets, outward)];
          const sweep = sweeps.get(part);
          if (sweep !== undefined) return [sweep, sweepFaces(outward ? { ...sweep, capsTurned: 0 } : sweep, positions, facets)];
          const revolution = revolutions.get(part);
          return [revolution, revolutionFaces(revolution, positions, facets)];
        };
        // The faces of the solids with their materials, or the first solid with a face the file stores none for.
        const solidsOf = (outward) => {
          const solids = [];
          for (const part of combination === undefined ? [id] : combination.members) {
            if (voids.includes(part)) continue;
            if (model.frozen?.[part] !== undefined) {
              solids.push(model.frozen[part]);
              continue;
            }
            const [form, built] = shapeOf(part, outward);
            for (const face of built) {
              const stored = data.faces[part]?.[face.key];
              if (stored === undefined) return { without: part };
              // The material of the parameter that gives it unless the face is painted, else the stored one; else what gives a face
              // without one its own.
              const own = form.material === null || stored[2] ? stored[0] : Math.trunc(values.get(form.material) ?? 0);
              face.material = own > 0 && materials.has(own) ? own : stored[1];
            }
            solids.push(built);
          }
          return { solids };
        };
        // Forms joined without voids are one solid, without the faces that lie inside it. Where the join gives no closed shape they
        // are drawn below, each whole: that shows the same outside. So are forms of more than one material: which of them gives a face
        // that two forms share its material is not known.
        if (!join && combination !== undefined && combination.members.length > 1) {
          const { solids } = solidsOf(true);
          const one = solids !== undefined && new Set(solids.flat().map((face) => face.material)).size === 1;
          const union = one ? joinForms(solids, []) : null;
          const painted = union === null || union.length === 0 ? null : joinForms.paint(union, solids, combination.paint, positions);
          const unionMeshes = painted === null ? null : meshesOf(painted, (face) => face.material, scale);
          if (unionMeshes !== null) {
            elements.push({ id, meshes: unionMeshes });
            continue;
          }
          // The painted pieces are those of the joined faces.
          if (combination.paint !== undefined) return refusal('unsupported-construct', 'paint of the faces of a split combination');
        }
        const { solids, without } = solidsOf(join);
        if (solids === undefined) return refusal('degenerate-geometry', without);
        const joined = join ? joinForms(solids, voids.map((part) => shapeOf(part, true)[1]), sparedOf(combination)) : solids.flat();
        if (joined === null) return refusal('degenerate-geometry', id);
        const faces = joinForms.paint(joined, solids, combination?.paint, positions);
        if (faces === null) return refusal('unsupported-construct', 'paint of the faces of a split combination');
        const meshes = meshesOf(faces, (face) => face.material, scale);
        if (meshes === null) return refusal('degenerate-geometry', id);
        elements.push({ id, meshes });
      }
      return addMembers(values, elements) ?? { elements };
    };

    return { count: data.types.length, compute };
  };

  globalThis.familyTypeProgram = async (json) => {
    // The numbers that are not finite are written as their text.
    const data = JSON.parse(json, (key, value) =>
      value === 'NaN' || value === 'Infinity' || value === '-Infinity' ? Number(value) : value);
    const own = await programOf(data);
    if (data.stored === undefined) return own;
    // A type shaped as saved that the model refuses is the shape the file stores, which C# gives for the types that may be.
    const stored = await programOf(data.stored);
    return {
      count: own.count,
      compute: (index) => {
        const answer = own.compute(index);
        return answer.refusal && data.types[index].fromStored ? stored.compute(index) : answer;
      },
    };
  };
})();
