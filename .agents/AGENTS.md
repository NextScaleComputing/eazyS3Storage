# Code Structure & Refactoring Rules

## 1. Code Refactoring & Method Length
- Keep methods and functions concise and focused on a single responsibility.
- Target a maximum length of **15 lines per method** where feasible.
- Extract complex logic into private helper methods or dedicated service classes.

## 2. Business Logic & Architecture
- Keep Controllers and APIs thin and focused on HTTP request/response orchestration.
- Encapsulate all core business logic inside **Repository** or **Service** layers.
- **API Folder Structure & Path Alignment**:
  - Always verify alignment between folder names and URL route paths when adding or updating APIs.
  - Distinguish between **Singular** folders (e.g., `Building/`, `Floor/`, `Zone/`, `VirtualFloor/`, `VirtualRoom/`) for resource-scoped endpoints (e.g., `/api/enterprises/{id}/floors/{id}/rooms`) and **Plural** folders (e.g., `Buildings/`, `Floors/`, `Zones/`, `VirtualFloors/`, `VirtualRooms/`) for top-level collection endpoints (e.g., `/api/enterprises/{id}/rooms`).
- **API Form Model / DTO**:
  - API Controller methods that receive input for Create or Update operations must always accept a **Model / DTO** (`[FromForm] MyFormModel model`) rather than individual separate parameters, keeping code clean, structured, and easy to maintain.

## 3. Clean UI & Front-End Structure
- Keep HTML views clean and modularized using **Partial Views** (`_PartialName.cshtml`).
- Always use Tailwind instead of custom CSS. Do not use inline CSS.
- **No ViewModels (`*ViewModel`)**:
  - Do NOT create or use `ViewModel` classes to pass data to Views, as they add unnecessary complexity and make code harder to maintain. Use existing Models/Entities directly or follow the standard API data-fetching pattern used by other pages in the project.
- **Read Layout & Template Before Designing**:
  - Before designing, creating, or updating any UI page, **always read `_ViewStart.cshtml`, the active `_Layout*.cshtml`, shared partials (such as Topbar/Sidebar/Header), and the project's CSS/Tailwind theme tokens first**.
  - Check what the main Layout already renders (such as Page Title, Breadcrumb, navigation menus, Topbar action buttons, and user/context info) so the page content integrates seamlessly without overlapping or duplicating elements from the Layout.
- **No Duplicate Buttons or Redundant Data**:
  - **Single Point of Action**: Do not place the same action button in multiple locations on the same page or duplicate buttons already present in the Layout (e.g., Add/Create, Edit, Delete, Save, Refresh, Back appearing simultaneously in the Header, Toolbar, and Card). Each action must have one clear primary placement according to the template.
  - **Empty State vs. Header CTA**: In views, tables, galleries, or modals that have both a header/toolbar primary action button (e.g., Add / Upload) and a centered Empty State CTA when there is no data, **show only the centered Empty State CTA when empty and hide the header/toolbar duplicate**; reveal the header/toolbar action button only when data exists (and hide data-only footer hints when empty).
  - **No Redundant Information**: Do not display the same dataset or heading redundantly across multiple sections of a page, or duplicate information already shown in the Layout (e.g., repeating page titles, statuses, or summary counts visible simultaneously in the same view).
- **Usability-First, Credible, Compact & Responsive Layout**:
  - **Credible & Consistent UX**: Design UIs that look **trustworthy and professional**, easy to use, and intuitive, with a clear visual hierarchy, predictable placement of data groups and action buttons, and **strict consistency with other pages in the system**.
  - **Compact & Balanced Spacing**: Keep spacing and padding **compact and balanced**; avoid excessive whitespace or oversized padding that wastes screen space and feels overly loose.
  - **Responsive Design**: Ensure responsiveness across all screen sizes (Desktop, Tablet, Mobile) using Tailwind responsive utilities (`sm:`, `md:`, `lg:`) so grids, flex containers, toolbars, tables, and drawers resize and stack cleanly without overflow or overlap.
  - **Flat & Clean Container Hierarchy**: Avoid unnecessary nested borders, boxes inside boxes, or multiple wrapper frames. Keep layout hierarchies clean, flat, and direct.
  - **No Colored Side Accent Lines / Stripes**: Strictly NO colored left/side accent borders, vertical accent bars, or inset colored stripes on any card, panel, section, or alert (`border-left`, `border-l-*`, `box-shadow: inset ...`, or gradient accent lines). Use a clean flat surface with a uniform, subtle 1px border on all four sides instead.
  - **Minimalist & Zero Clutter**: Keep the design clean, compact, and easy to scan (Clean, Compact, Low Noise):
    - Remove unnecessary subtitles and descriptive paragraphs beneath headings.
    - Avoid long instructional banners or step-by-step callout strips that clutter the view.
    - Display only high-signal metrics and essential data that are actively used.
- **Template-Aligned Color Palette**:
  - Strictly use the color palette (backgrounds, text, borders, Primary/Secondary buttons, status Badges/Chips/Alerts) **defined by the project's main Template and `_Layout`**. Do not invent new colors or use flashy colors that clash with other pages in the system.
  - Maintain a consistent, cohesive color tone across all pages and components rather than using fragmented, arbitrary colors.
  - **No Left Accent Stripes / Colored / Gradient Lines**: Strictly NO thick colored side stripes, gradient lines, or vertical accent bars on alert/notification cards (`border-l-*`, gradient accent lines, or colored vertical stripes). Use a clean flat card with a consistent, subtle 1px border matching the template on all four sides, or a simple clean icon/dot.
- **UI Consistency & Template Alignment Across Pages**:
  - When creating a new page or updating an existing one, always inspect and compare against other pages in the same Area/Module to maintain visual and behavioral consistency.
  - **Confirming UI Direction with User**: Before implementing UI work, always ask the user first whether to follow the existing template pattern (e.g., Table Grid with Drawer Side Panel) or design an alternative layout.
  - **Table / Grid Template**: Check which table template pattern is used in that Area (e.g., `EazyGrid.create`, search toolbar config, Column Chooser, badges, Actions column, and Batch Delete) and follow the exact same structure and styling.
  - **Drawer / Side Panel Convention**: Check whether other pages in that Area use a Drawer for Create/Edit (e.g., `_EazyMapSidePanel.cshtml`). If so, extract a Partial Form (`_...Form.cshtml`) and implement Add/Edit/Delete consistently inside the Drawer. Any table-based page must also include batch actions using the template's table checkboxes.
- **Typography Standard (IBM Plex)**:
  - Always use **IBM Plex Sans** for interface/body typography and **IBM Plex Mono** for technical values (S3 keys, bucket/object paths, hashes, byte sizes, timestamps, and IDs), with `tabular-nums` on all numeric figures.
- **UI/UX Design Intelligence & Skills Integration**:
  - Whenever designing, improving, or building UI/UX (Frontend Design / Razor Views / CSS / Component Layout), always study and follow the `frontend-design`, `ui-ux-pro-max`, and `unslop` skills.
  - Apply UX/UI principles to elevate usability and layout clarity while strictly preserving the main template's color palette and structure for the medical and IoT platform, avoiding AI cliché aesthetics or unnecessary ornamentation.
  - **`unslop` Scope (Polish Mode by Default)**:
    - When using `unslop` on existing EazyTrax pages, run in **Polish mode**: fix spacing rhythm (4px grid), alignment, hierarchy, contrast, micro-copy clarity, and AI clutter (glows, hue gradients, emoji labels, redundant badges/subtitles, noisy motion) while **strictly preserving** the `_Layout` color palette, font family, navigation shell, and `EazyGrid`/Drawer conventions.
    - Do NOT let `unslop` override the project's existing brand palette, typography, or layout structure, and do NOT generate hero images or `story.html`/video outputs unless explicitly requested by the user (e.g., for a full redesign or standalone landing page).

## 4. Database Migrations
- Do NOT generate EF Core migration files automatically.
- Database migrations and EF Core schema updates will be created and managed manually by the USER. Focus on code, models, repositories, controllers, and views.
- **Strict EF Core Migrations Only**: Never execute raw SQL statements directly against MySQL/MariaDB to add/alter columns or modify the database schema—not even for testing. All schema changes must go through EF Core Migrations exclusively to prevent schema drift and deployment errors across environments.
