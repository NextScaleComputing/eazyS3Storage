# EazyStorage Design System — Master Source of Truth

## Direction
- **Product:** Self-hosted S3-compatible object storage operations console for infrastructure engineers and operators.
- **Character:** Exact, quiet, disciplined, operational.
- **World:** Precision server instrumentation and technical storage ledgers — crisp white paper surfaces on cool slate canvas, hairline rules, monospace identifiers, and tabular telemetry.
- **Moments:** Storage capacity / quota progress bars, disk-space telemetry, and object version/protection ledgers carry color and weight; everything around them stays quiet.
- **Signature:** Crisp monospace badges and tabular-numeral storage readouts (`IBM Plex Mono`) paired with a single cobalt-blue (`#2563EB`) active-state/primary-action accent and zero decorative clutter.

## Color Tokens (Crisp Light Infrastructure Console)
- **Canvas:** `#F8FAFC` (`bg-slate-50`)
- **Surface:** `#FFFFFF` (`bg-white`)
- **Subtle Surface / Table Header:** `#F8FAFC` / `#F1F5F9` (`bg-slate-50` / `bg-slate-100`)
- **Border (1px hairline, all four sides — no colored left accent stripes):** `#E2E8F0` (`border-slate-200`) / `#CBD5E1` (`border-slate-300` on inputs)
- **Primary Text:** `#0F172A` (`text-slate-900`)
- **Secondary Text:** `#475569` (`text-slate-600`)
- **Muted Text:** `#64748B` (`text-slate-500`)
- **Primary Accent:** `#2563EB` (`bg-blue-600` hover `#1D4ED8` `bg-blue-700`, subtle tint `bg-blue-50 text-blue-700 border-blue-200`)
- **Semantic Statuses (muted, high-contrast pills):**
  - Healthy / Active: `bg-emerald-50 text-emerald-700 border-emerald-200`
  - Warning / Grace / Suspended: `bg-amber-50 text-amber-800 border-amber-200`
  - Danger / Critical / Revoked: `bg-rose-50 text-rose-700 border-rose-200`

## Typography
- **Interface Font:** `IBM Plex Sans` (weights `400`, `500`, `600`, fallback `-apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif`)
- **Technical / Mono Font:** `IBM Plex Mono` (weights `400`, `500`, `600`, fallback `ui-monospace, SFMono-Regular, Menlo, monospace`)
- **Rules:**
  - Sentence case everywhere — no tracked-out ALL-CAPS eyebrows or labels.
  - Hierarchy via size and slate tone, not heavy `font-bold`/`font-extrabold` everywhere (`font-semibold` max for headings/primary labels, `font-medium` for nav/buttons/table headers).
  - Always apply `tabular-nums` to counts, sizes, timestamps, and percentages.
  - Use `font-mono` for access keys, object keys, hashes, correlation IDs, and endpoints.

## Layout & Spacing (4px Grid)
- **Shell:** 240px (`w-60` / `lg:grid-cols-[15rem_minmax(0,1fr)]`) left sidebar on `#FFFFFF` with `border-r border-slate-200`, fluid main content on `#F8FAFC` capped at `max-w-7xl` with `px-5 py-6 sm:px-8`.
- **Navigation:** Compact 36px rows (`py-2 px-3 rounded-lg`), 16px Lucide-style inline SVG icons (`h-4 w-4 stroke-[1.75]`), quiet right-aligned mono counts, subtle cobalt-tinted active state (`bg-blue-50 text-blue-700 font-medium`).
- **Radii:** Controls/buttons/inputs `rounded-lg` (8px), cards/tables/panels `rounded-xl` (12px), drawers/modals `rounded-xl` (12px).
- **No Emojis:** Replace all emoji icons (`📄`, `🖼️`, `📁`, etc.) with uniform 16px SVG line icons.
- **Motion:** `transition-colors duration-150` only; no looping animations, no hover scale transforms, no `transition-all`.
