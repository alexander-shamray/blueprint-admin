import { ApiOperation, Identity } from '../../core/host/host-types';
import { buildUrl } from '../api/request-builder';
import { ScenarioCalls } from './scenario-calls';
import { StepKey, stepCorrelationId } from './scenario-run';
import { isNotClaimable } from './scenario-verdicts';

/**
 * Packs the confirmed order as a packer does (run-locally.md, "Pack a confirmed order"): the claim, then the packing under
 * it. Where Ordering's packing step is off the order was packed as it was confirmed, so its claim is refused as not
 * claimable; the packing is still asked for, since the platform refuses it on an order that is not packed and cannot be.
 */
export async function packOrder(
  calls: ScenarioCalls,
  claim: ApiOperation,
  pack: ApiOperation,
  run: string,
  identity: Identity,
  orderId: string,
): Promise<boolean> {
  if (calls.cancelled) return false;

  const key: StepKey = 'pack';
  const correlationId = stepCorrelationId(run, key);
  const send = async (operation: ApiOperation, sentBefore: boolean) => {
    const url = buildUrl(operation.url, { [operation.pathParameters[0]?.name ?? 'id']: orderId }, {});
    calls.patch(key, { state: 'running', correlationId, request: `${operation.method} ${url}` });
    const body = operation.exampleBody ?? '';
    const result = await calls.exchange(key, operation.method, url, body, identity, correlationId, sentBefore);
    if (result) calls.patch(key, { status: result.status, body: result.body });
    return result;
  };

  const claimed = await send(claim, false);
  if (claimed === null) return false;
  const taken = claimed.status >= 200 && claimed.status < 300;
  if (!taken && !isNotClaimable(claimed.status, claimed.body)) {
    const detail = $localize`The claim answered ${claimed.status}:status:, so the order was not packed.`;
    calls.patch(key, { state: 'failed', detail });
    return false;
  }

  // A Cancel pressed during the claim does not stop the packing: it would leave the order claimed by nobody at work on it.
  const packed = await send(pack, true);
  if (packed === null) return false;
  const ok = packed.status >= 200 && packed.status < 300;
  calls.patch(key, {
    state: ok ? 'ok' : 'failed',
    detail: !ok
      ? $localize`The packing answered ${packed.status}:status:, so the order was not packed.`
      : taken
        ? $localize`Claimed, then marked packed.`
        : $localize`Already packed: the platform packed the order as it confirmed it, so its claim was refused with 422 order.not_claimable and this changed nothing.`,
  });
  return ok;
}
