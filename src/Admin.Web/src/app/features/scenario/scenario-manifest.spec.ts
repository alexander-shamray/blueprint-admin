import { ApiCatalogView, ApiOperation, RunbookCatalogue, ScenarioStepSpec } from '../../core/host/host-types';
import {
  RunnableScenario,
  causesOf,
  libraryEntries,
  readPath,
  resolveScenario,
  runnableScenario,
  scenarioSteps,
  writePath,
} from './scenario-manifest';

// A manifest scenario (adopter manifest design §4.7, §6.2, §11): a path's reach, the library's entries, and what a
// chosen one is resolved against. Its steps taken by the runner are scenario-manifest-run.spec.ts's.

function operation(id: string, members: Partial<ApiOperation> = {}): ApiOperation {
  const [source, name] = id.split(':');
  return {
    id,
    source,
    name,
    method: 'POST',
    url: `http://localhost:5100/${name}`,
    pathParameters: [],
    queryParameters: [],
    exampleBody: null,
    hasCommandId: false,
    edgePolicy: 'authenticated',
    available: true,
    ...members,
  };
}

const publish = operation('catalog:PublishProduct', {
  exampleBody: '{"commandId":"x","name":"Mug"}',
  hasCommandId: true,
});
const place = operation('ordering:PlaceOrder', {
  exampleBody: '{"commandId":"x","items":[{"productId":"p","quantity":1}]}',
  hasCommandId: true,
});
const award = operation('loyalty:GetAward', {
  method: 'GET',
  url: 'http://localhost:5000/api/v1/loyalty/orders/{id}/points',
  pathParameters: [{ name: 'id', required: true, type: 'string' }],
});

const catalog: ApiCatalogView = {
  operations: [publish, place, award],
  sources: [],
} as unknown as ApiCatalogView;

const runbooks: RunbookCatalogue = {
  error: null,
  runbooks: [
    {
      runbook: 'outbox-growth',
      alerts: ['OutboxGrowth'],
      script: true,
      reason: null,
      phases: [
        {
          alert: 'OutboxGrowth',
          impact: 'outage',
          confirmation: 'confirm',
          confirmWith: 'cause',
          sustained: true,
          firesWithinSeconds: 840,
          clearsWithinSeconds: 840,
        },
      ],
    },
  ],
};

function scenario(steps: ScenarioStepSpec[]): RunnableScenario {
  return {
    key: 'acme-shop/points',
    manifest: 'acme-shop',
    name: 'points',
    title: 'Points',
    intro: 'Points.',
    owner: 'acme/shop-stack',
    steps,
  };
}

describe('a path into a body', () => {
  it('reads members and indexes, the empty path being the whole body, and nothing past an end', () => {
    const body = { items: [{ productId: 'p' }], total: 3 };

    expect(readPath(body, '')).toBe(body);
    expect(readPath(body, 'items.0.productId')).toBe('p');
    expect(readPath(body, 'items.1.productId')).toBeUndefined();
    expect(readPath(body, 'total.cents')).toBeUndefined();
  });

  it('writes an existing member or adds one to an object, and never creates an array or an element', () => {
    const body: Record<string, unknown> = { items: [{ productId: 'p' }] };

    expect(writePath(body, 'items.0.quantity', 2)).toBe(true);
    expect(writePath(body, 'note', 'x')).toBe(true);
    expect(body).toEqual({ items: [{ productId: 'p', quantity: 2 }], note: 'x' });
    expect(writePath(body, 'items.1', {})).toBe(false);
    expect(writePath(body, 'missing.field', 1)).toBe(false);
    expect(writePath(body, '', 1)).toBe(false);
  });
});

describe('the library', () => {
  const scenarios = [
    { name: 'points', title: 'Points', intro: 'i', owner: 'o', steps: [], errors: [] },
    { name: 'broken', title: 'Broken', intro: null, owner: null, steps: null, errors: ['scenarios[1] has no intro.'] },
  ];

  it("lists each scenario under its manifest's name, a refused one with its failures, and runs only one that passed", () => {
    const entries = libraryEntries('acme-shop', scenarios);

    expect(entries.map((e) => e.key)).toEqual(['acme-shop/points', 'acme-shop/#1']);
    expect(entries[0].title).toBe('Points (from the manifest acme-shop)');
    expect(entries[1].errors).toEqual(['scenarios[1] has no intro.']);
    expect(runnableScenario('acme-shop/points', 'acme-shop', 'm', scenarios)?.owner).toBe('m; o');
    expect(runnableScenario('acme-shop/#1', 'acme-shop', 'm', scenarios)).toBeNull();
    // A refused scenario is keyed by its place, whatever name it was given: a clash, or one written as another's place key.
    const clash = libraryEntries('acme-shop', [
      ...scenarios,
      { ...scenarios[0], errors: ['clash'] },
      { ...scenarios[1], name: '#2' },
    ]);
    expect(clash.map((e) => e.key)).toEqual(['acme-shop/points', 'acme-shop/#1', 'acme-shop/#2', 'acme-shop/#3']);
    expect(runnableScenario('deliver', 'acme-shop', 'm', scenarios)).toBeNull();
  });

  it('titles each step row by its kind and id', () => {
    const rows = scenarioSteps(
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
      ]),
    );

    expect(rows.map((r) => r.title)).toEqual(['Cause: lag', 'Restore: unlag']);
    expect(rows.map((r) => r.kind)).toEqual(['cause', 'restore']);
  });
});

describe('resolveScenario', () => {
  const steps: ScenarioStepSpec[] = [
    { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
    { id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', as: 'demo', save: { product: '' } },
    {
      id: 'place',
      kind: 'call',
      operation: 'ordering:PlaceOrder',
      set: [{ field: 'items.0.productId', from: 'product' }],
      save: { order: '' },
    },
    { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
  ];

  it('runs a scenario whose every read answers, and names the cause its confirmation', () => {
    const resolved = resolveScenario(scenario(steps), catalog, ['demo'], runbooks);

    expect(resolved.missing).toEqual([]);
    expect(Object.keys(resolved.operations ?? {})).toEqual(['catalog:PublishProduct', 'ordering:PlaceOrder']);
    expect(causesOf(scenario(steps), runbooks)).toEqual([
      expect.objectContaining({ step: 'lag', runbook: 'outbox-growth', confirmWith: 'cause' }),
    ]);
  });

  it('names each read a scenario cannot start without', () => {
    const missing: ScenarioStepSpec[] = [
      { id: 'lag', kind: 'cause', runbook: 'stuck-saga', phase: 'Nope', within: 60 },
      { id: 'gone', kind: 'call', operation: 'loyalty:Missing' },
      { id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', as: 'nobody' },
      { id: 'place', kind: 'call', operation: 'ordering:PlaceOrder', set: [{ field: 'buyer.name', value: 'x' }] },
      { id: 'read', kind: 'call', operation: 'loyalty:GetAward', set: [{ field: 'a', value: 1 }] },
      { id: 'unlag', kind: 'restore', runbook: 'stuck-saga', within: 60 },
    ];

    const resolved = resolveScenario(scenario(missing), catalog, ['demo'], runbooks);

    expect(resolved.operations).toBeNull();
    expect(resolved.missing).toEqual([
      'The game day lists no runbook stuck-saga',
      'loyalty:Missing is not in the operation catalog',
      'nobody is not a realm user the host lists, so step publish has nobody to send as',
      "Step place sets buyer.name, which reaches no object in ordering:PlaceOrder's example",
      'Step read sets fields, but loyalty:GetAward has no JSON example body to set them in',
    ]);
    // A null `as` is absent, as the host reads it, so the step sends as the run's own user.
    const nullAs: ScenarioStepSpec[] = [{ id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', as: null }];
    expect(resolveScenario(scenario(nullAs), catalog, [], runbooks).missing).toEqual([]);
    expect(resolveScenario(scenario(steps), catalog, ['demo'], null).missing).toEqual([
      "The game day's runbooks could not be read, so outbox-growth cannot be checked",
    ]);
  });
});
