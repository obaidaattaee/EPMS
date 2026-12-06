# EPMS web (tenant app)

React 19 + Vite + Tailwind 4 + TanStack Router/Query. The look comes from `mockup/` through `@epms/ui`.

```powershell
pnpm install
pnpm --filter @epms/web dev        # http://nour.localhost:5173 (proxies /api to :8080)
pnpm --filter @epms/web test       # Vitest
pnpm --filter @epms/web e2e        # Playwright + axe (API and Vite must be running)
pnpm -w run typecheck; pnpm -w run lint; pnpm -w run i18n:check
```

Dev pages: `/dev/design-kit` (every component, both languages, dark mode) and `/dev/sample` (kernel round trip: create, upload scan, audit verify). Switch the dev identity from the avatar menu.

## Add a route

1. Create the page in `src/modules/<module>/pages/`. Wrap it in `<Page titleKey=…>` from `src/pages/system.tsx`.
2. Register it in `src/router.tsx`. Guard it with the same permission rule as its nav item, so a deep link without the permission shows the 403 page.
3. Read data with `useApiQuery` / `useApiList` and write with `useApiMutation` from `@epms/api-client`. Never call `fetch` directly.

## Add a nav item

Add it to `src/modules/<module>/nav.ts`: `{ id, icon, labelKey, permission, flag? }`. Build `permission` with `perm`, `anyOf` and `allOf` from `@epms/permissions`. Never use a role name; the ESLint rule `epms/no-role-checks` and `nav.test.ts` enforce this. `nav.test.ts` compares the menu for every role template with the mockup, so update the mockup first if the design changes.

## Add i18n keys

Keys are flat (`area.thing`). Add them to `packages/i18n/scripts/extras.mjs` as `[en, ar]`, then run `pnpm --filter @epms/i18n generate`. `i18n:check` fails on missing keys, empty values or mismatched `{{placeholders}}`. ESLint fails on literal JSX text. Use logical CSS only (`ms-`, `pe-`, `start-`, `text-start`). `epms/no-physical-direction` rejects `ml-`, `left-` and similar.

## Screen states

Every data screen handles all six states with `<ScreenState kind=…>` from `@epms/ui`: `loading` (or a skeleton), `empty`, `error` (pass `traceId` from `ApiError`), `forbidden`, `offline` and `notFound`. Toasts use `toast()`. Destructive actions offer undo.

## Document page slots (M03)

The document page (`/documents/{code}`) is a frame. Later modules add tabs and side cards through the registry in
`src/modules/lib/slots.ts`, without editing the page:

```ts
// e.g. src/modules/versions/routes.ts (M05), loaded with the module's pages
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { VersionsTab } from './VersionsTab';

registerDocumentPanel({
  id: 'versions',            // registering the same id again replaces the panel
  area: 'tab',               // 'tab' = extra tab after Content / Related / Attachments; 'side' = card in the side column
  order: 30,                 // lower first; ties sort by id
  labelKey: 'nav.versions',  // i18n key of the tab label or card title
  permission: perm('doc.view_published'), // optional: hidden without it (the API still checks its own data)
  flag: 'versions.history',  // optional: feature flag from /me that must be on
  component: VersionsTab,    // receives { detail: DocumentDetail }
});
```

M03 registers one side panel itself, `frameworks` ("Mapped to frameworks"), which M15 replaces with the control mapping.
