import { ApiCatalogView, ApiOperation, ScenarioStepSpec } from '../../core/host/host-types';
import { RunnableScenario } from './scenario-manifest';

// The catalog and the scenario the manifest scenario's specs share (adopter manifest design §4.7, §6.2).

export function operation(id: string, members: Partial<ApiOperation> = {}): ApiOperation {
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

export const publish = operation('catalog:PublishProduct', {
  exampleBody: '{"commandId":"x","name":"Mug"}',
  hasCommandId: true,
});
export const place = operation('ordering:PlaceOrder', {
  exampleBody: '{"commandId":"x","items":[{"productId":"p","quantity":1}]}',
  hasCommandId: true,
});
export const award = operation('loyalty:GetAward', {
  method: 'GET',
  url: 'http://localhost:5000/api/v1/loyalty/orders/{id}/points',
  pathParameters: [{ name: 'id', required: true, type: 'string' }],
});

export const catalog: ApiCatalogView = {
  operations: [publish, place, award],
  sources: [],
} as unknown as ApiCatalogView;

export function scenario(steps: ScenarioStepSpec[]): RunnableScenario {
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
