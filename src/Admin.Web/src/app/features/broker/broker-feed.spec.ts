import { TestBed } from '@angular/core/testing';
import { Subject, throwError } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { DeadLetterPlan, QueuesView } from '../../core/host/host-types';
import { PHONE_VIEW } from '../../core/phone/phone-view';
import { AUTO_REFRESH_MS, BrokerFeed, exchangeName, filterOf } from './broker-feed';
import { brokerHost, deadLetterPlan, plan, queues } from './broker-testing';

describe('BrokerFeed', () => {
  let host: ReturnType<typeof brokerHost>;

  beforeEach(() => {
    host = brokerHost();
    TestBed.configureTestingModule({ providers: [{ provide: HostClient, useValue: host }] });
  });

  it('polls every 5 seconds', () => {
    expect(AUTO_REFRESH_MS).toBe(5000);
  });

  it('reads nothing until a widget asks, and reads each of the four apart', () => {
    const feed = TestBed.inject(BrokerFeed);

    expect(host.brokerQueues).not.toHaveBeenCalled();
    feed.exchanges.refresh();

    expect(host.brokerExchanges).toHaveBeenCalledTimes(1);
    expect(host.brokerQueues).not.toHaveBeenCalled();
    expect(host.brokerBindings).not.toHaveBeenCalled();
    expect(host.brokerPermissions).not.toHaveBeenCalled();
  });

  it("holds the two tools' plans: undefined while pending, null for one the host does not answer", () => {
    const pending = new Subject<never>();
    host.projectionPlan.mockReturnValue(pending);
    host.deadLetterPlan.mockReturnValue(throwError(() => new Error('down')));
    const feed = TestBed.inject(BrokerFeed);

    expect(feed.projectionPlan()).toBeUndefined();
    expect(feed.deadLetterPlan()).toBeNull();
    pending.complete();
  });

  it('asks again for a plan the host did not give, one read at a time, and never for one it gave', () => {
    host.deadLetterPlan.mockReturnValueOnce(throwError(() => new Error('down')));
    const feed = TestBed.inject(BrokerFeed);
    expect(feed.deadLetterPlan()).toBeNull();
    const again = new Subject<DeadLetterPlan>();
    host.deadLetterPlan.mockReturnValue(again);

    feed.readMissingPlans();
    feed.readMissingPlans();
    expect(host.deadLetterPlan).toHaveBeenCalledTimes(2);
    expect(feed.deadLetterPlan()).toBeNull();

    again.next(deadLetterPlan);
    again.complete();
    feed.readMissingPlans();
    expect(feed.deadLetterPlan()).toEqual(deadLetterPlan);
    expect(host.deadLetterPlan).toHaveBeenCalledTimes(2);
    expect(host.projectionPlan).toHaveBeenCalledTimes(1);
  });

  it("asks for no plan on the phone, whose host refuses it both tools' plans", () => {
    TestBed.overrideProvider(PHONE_VIEW, { useValue: true });
    const feed = TestBed.inject(BrokerFeed);

    feed.readMissingPlans();

    expect(feed.deadLetterPlan()).toBeNull();
    expect(host.deadLetterPlan).not.toHaveBeenCalled();
    expect(host.projectionPlan).not.toHaveBeenCalled();
  });

  it('holds the plan the host gave', () => {
    expect(TestBed.inject(BrokerFeed).projectionPlan()).toEqual(plan);
  });

  it('reads the queues at once for something that happened, and owes a read when one is out', () => {
    const feed = TestBed.inject(BrokerFeed);
    feed.readQueuesAgain();
    expect(host.brokerQueues).toHaveBeenCalledTimes(1);

    const inFlight = new Subject<QueuesView>();
    host.brokerQueues.mockReturnValueOnce(inFlight);
    feed.queues.refresh();
    feed.readQueuesAgain();
    expect(host.brokerQueues).toHaveBeenCalledTimes(2);

    inFlight.next(queues);
    inFlight.complete();
    TestBed.tick();

    expect(host.brokerQueues).toHaveBeenCalledTimes(3);
  });

  it('numbers an open request, so the same queue asked twice is two requests', () => {
    const feed = TestBed.inject(BrokerFeed);

    feed.requestOpen('a_error');
    feed.requestOpen('a_error');

    expect(feed.openRequest()).toEqual({ queue: 'a_error', n: 2 });
  });

  it('hands an open request to the first workbench that claims it, and to none after', () => {
    const feed = TestBed.inject(BrokerFeed);

    feed.requestOpen('a_error');

    expect(feed.claimOpen(1)).toBe('a_error');
    expect(feed.claimOpen(1)).toBeNull();
    feed.requestOpen('b_error');
    expect(feed.claimOpen(1)).toBeNull();
    expect(feed.claimOpen(2)).toBe('b_error');
  });

  it('names the default exchange and reads a config filter case-insensitively', () => {
    expect(exchangeName('')).toBe('(default)');
    expect(exchangeName('amq.topic')).toBe('amq.topic');
    expect(filterOf({ filter: '  Bff ' })).toBe('bff');
    expect(filterOf({ filter: 7 })).toBe('');
    expect(filterOf({})).toBe('');
  });
});
