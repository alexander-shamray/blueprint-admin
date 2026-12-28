import { isPhoneAddress } from './phone-view';

describe('isPhoneAddress', () => {
  it.each(['127.0.0.1', 'localhost', 'LOCALHOST', '[::1]'])('is false at %s, where the console is operated', (name) => {
    expect(isPhoneAddress(name)).toBe(false);
  });

  it.each(['console.example.ts.net', 'localhost.example.ts.net'])('is true at %s', (name) => {
    expect(isPhoneAddress(name)).toBe(true);
  });
});
