/**
 * The second fake host, with the assistant switched off (AI assistant design §9.1): playwright.config.ts starts it.
 * Its port is one neither the host's own (`AdminOptions.Port`) nor the SPA dev server's (`angular.json`) is, so a
 * developer's running console is never taken for it, and `npm start` still binds while the smoke runs.
 */
export const OFF_PORT = 5310;
export const OFF_URL = `http://127.0.0.1:${OFF_PORT}`;

/**
 * The third fake host, which loads e2e/adopter-manifest.json (adopter manifest design §11), for manifest.spec.ts. The
 * platform's two hosts load none, so a count the other specs hold is the platform's alone.
 */
export const MANIFEST_PORT = 5320;
export const MANIFEST_URL = `http://127.0.0.1:${MANIFEST_PORT}`;

/**
 * The fourth fake host, told an invented phone's name (spec §8), for phone.spec.ts. The name is under `example`, which
 * no tailnet has, and the spec's browser is told it is this machine.
 */
export const PHONE_PORT = 5330;
export const PHONE_NAME = 'console.example.ts.net';
export const PHONE_URL = `http://${PHONE_NAME}:${PHONE_PORT}`;
