# The Playwright image gate

**The claim: the image `ci.yml`'s `smoke-shard` job runs in is the Playwright
the SPA installs, pinned by digest.** The shards take the browsers and their
system packages from the official image rather than from the Ubuntu mirrors
(#948), and an image of another version makes Playwright refuse to start, or
drive browsers the package does not expect.

## What it reads

- The `smoke-shard` job of `.github/workflows/ci.yml`: one `container:`
  mapping holding one `image:` key, which must read
  `mcr.microsoft.com/playwright:v<x.y.z>-<distro>@sha256:<64 hex>`. A missing
  job, container or image fails, so a gate that read nothing never passes.
- `src/Admin.Web/package.json`: `@playwright/test` must be one exact version,
  equal to the image's.
- `src/Admin.Web/package-lock.json`: what `npm ci` installs, `@playwright/test`,
  `playwright` and `playwright-core`, each equal to the image's version.

## What it does not claim

- That the digest belongs to the tag. The digest is what the runner pulls; the
  tag beside it is read for its version only. Moving the pin means reading the
  new tag's digest from the registry, for example with `docker buildx
  imagetools inspect mcr.microsoft.com/playwright:v<x.y.z>-noble`.
- Anything about Dependabot: it bumps `@playwright/test` and not the image, so
  its pull request turns this gate red. Nothing is pushed to its branch
  (`docs/commands/deps.md`, *Never a push to its branch*): the image moves in
  the repair pull request that lands the bump, and Dependabot closes its own
  once a rebase finds the bump already on `main`.

## How it runs

The `smoke` job, the required check that aggregates the shards, runs it; its
suite runs in `gate-suites`, and holds the wiring too: `smoke` fails unless
every shard succeeded, and every shard index runs once. Locally:

```bash
py -3.12 -m unittest discover -s .github/playwright-image-gate
py -3.12 .github/playwright-image-gate/playwright_image_gate.py
```
