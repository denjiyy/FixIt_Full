# FixIt — Flow Overview

A high-level, narrative walkthrough of every flow in the platform. Each flow is told from the user's perspective with light technical anchors (page names, endpoints, collections) — overview level, not deep implementation detail.

## Orientation

There's **one backend** (one REST API + shared services + one MongoDB Atlas database), and **two front-ends** sit on top of it:

- **Web app** — server-rendered Razor Pages (e.g. `Report.cshtml`), plus a JSON API for in-page actions like voting.
- **Mobile app** — .NET MAUI, which only ever talks to that JSON API.

So most flows are "same outcome, two entry points." The web logs users in with a **session cookie**; mobile logs in with a **JWT token**. Below, each flow is described once, noting where web and mobile differ.

---

## Contents

- [Accounts & Authentication](#accounts--authentication)
- [Reporting & Managing Issues](#reporting--managing-issues)
- [Engagement](#engagement)
- [Safety / Hazards](#safety--hazards)
- [Profiles & Gamification](#profiles--gamification)
- [Settings](#settings)
- [Admin & Moderation](#admin--moderation)
- [Analytics & AI](#analytics--ai)
- [Behind-the-scenes / system flows](#behind-the-scenes--system-flows)
- [Gotchas](#gotchas)

---

## Accounts & Authentication

**Register** — A new user fills the form (web: `/Identity/Account/Register`; mobile: the Register page reached from the login screen's "Sign Up" link). The system does a POST that creates the user record in the Atlas `Users` collection and emails them a confirmation link. On web they're sent to a "check your email" page; on mobile the same POST (`api/auth/register`) hands back JWT tokens and drops them straight onto the Home feed.

**Login** — User enters email + password. Web does a POST that signs them in with a session **cookie**; mobile does a POST (`api/auth/login`) that returns an **access token + refresh token**, which it stashes in the phone's secure storage. (Note: logging in only authenticates — the account itself was created at registration.)

**Logout** — Ends the session. Web clears the cookie; mobile POSTs `api/auth/logout`, which also bumps a "token version" number on the server so any old tokens stop working.

**Email confirmation** — User clicks the link from their inbox, which hits a GET that marks their email as confirmed. There's a "resend" path too, worded carefully so it never reveals whether an address is registered.

**Password reset** — User asks to reset (web: `ForgotPassword`; mobile: a Forgot Password screen → `api/auth/forgot-password`), gets an emailed link, and lands on a reset page where they set a new password. It only acts on confirmed accounts but never tells you if an account exists.

**Google sign-in (OAuth)** — User taps "Sign in with Google," gets bounced to Google, and Google bounces them back to a callback. The system either signs them into a matching account, links Google to an existing account with the same verified email, or offers to create a new account. (On mobile, "Connected Accounts" actually opens the system browser and reuses this same web OAuth handshake rather than the JSON API.)

**Token refresh (mobile, automatic)** — Invisible to the user. Every authenticated mobile request passes through a handler that attaches the token; if the server answers "401 expired," it silently POSTs `api/auth/refresh` to get a fresh pair of tokens and replays the original request once. If refresh fails, it logs the user out.

**Admin login** — Staff use a separate `/admin/login`. It only lets in accounts with the Admin or Moderator role, sending moderators to the issues queue and admins to the dashboard.

---

## Reporting & Managing Issues

**Report an issue** — The headline flow. The user opens the report form (web: `/issues/create`; mobile: the center "Report" button, which requires login). They enter a title/description, drop a pin on a Leaflet map that reverse-geocodes into a street address, and optionally attach up to 5 photos. Along the way the form can call AI helpers for draft suggestions (category/severity) and a "this might already be reported" duplicate hint. On submit, a POST creates the issue in the `issues` collection, photos upload separately into media storage, and the reporter earns reputation points. Whether the report shows their name or "Anonymous" is **not** a checkbox here — it's driven by an account-level *Anonymous reporting* setting they toggle in Settings.

**Browse / filter / search issues** — User opens the list (web: `/issues`; mobile: the Home feed and the Explore tab). The system GETs a page of issues, filterable by status, priority, category, date, and free-text search, with sorting and pagination. Mobile additionally has an "AI" box where you type plain English ("flooding near me last week") and it translates that into structured filters before re-querying.

**Issues by city / by tag** — Variants of browsing that scope the list to one city or one hashtag.

**View an issue's detail** — User taps an issue. The system loads it, records a "view" event, pulls in its photos and comments, and either shows the AI analysis or quietly queues one to be generated. This page is also where voting and commenting happen. (Mobile polls every few seconds for the AI analysis to finish, then renders it.)

**Edit / delete an issue** — The owner (or an admin) opens the edit form and POSTs/PUTs changes to title/description/address, or deletes it after a confirmation prompt.

**My issues** — A "your reports" list (mobile reaches it from Profile) that GETs only the issues the current user created, with a little fix-rate stat.

---

## Engagement

**Vote** — On a card or the detail page, the user taps up/down. That fires a POST (`api/issues/{id}/vote`) which writes a row to the `votes` collection and updates the running upvote/downvote totals on the issue; an upvote also awards the issue's author reputation. The UI updates immediately, optimistically.

**Comment** — User types a comment and posts it; it's saved to the `comments` collection and earns the commenter reputation. Comments can be liked/disliked, and they honor the same anonymous-reporting account setting. Sorting (newest / oldest / most-liked) happens on the client.

**Status updates / official responses** — There's no separate "official response" feature; instead officials and admins change an issue's **status** (e.g. New → In Progress → Resolved) with an attached note. Each change records a status-history entry and writes an audit-log record.

---

## Safety / Hazards

**Hazard map ("Hazard Mode")** — User opens the safety map (web: `/safety/hazardmode`; mobile: reachable from Home/Alerts/Profile). It uses their location and GETs nearby and critical hazards as map pins.

**Report a hazard** — From that map, the user drops a pin, picks a hazard type + severity, and adds a short description. A POST creates it in the `hazards` collection (anonymous again governed by the account setting).

**Confirm a hazard** — Other users tap "confirm" to corroborate a hazard (a community-trust signal). The first confirmation awards the original reporter reputation.

**Resolve / edit / delete / restore a hazard** — Admin-only lifecycle actions; resolve and delete are audited.

**Alerts** — The mobile Alerts tab is a dedicated list of critical hazards in the user's city, with a one-tap confirm and a shortcut to the full map.

**Alert & severity preferences** — In Settings the user chooses which hazard categories they care about, a radius, and a minimum severity; this is also where the *Anonymous reporting* toggle lives.

---

## Profiles & Gamification

**Reputation & achievements** — A "flow" with no button: points are awarded as side effects of the actions above (reporting +5, an upvote received +2, comment, issue fixed +10, hazard confirmed +10, etc.). Crossing point thresholds bumps the user's **trust level** (New → Active → Trusted → Leader) and can unlock named achievements.

**Own / public profile** — A user views their own profile (reputation, trust level, recent reports) or taps an author's name to see that person's public profile, which respects their public/private visibility setting.

**Leaderboards** — Weekly, monthly, and all-time rankings plus a "your standing" card. These are precomputed and refreshed on a schedule (see background jobs).

---

## Settings

A hub of small POST-back flows: **email preferences** (which notifications you get), **privacy** (public/private profile + the anonymous-reporting toggle), **city preference** (your default city), **language** (English / Bulgarian, via a culture cookie), and on mobile **theme** (system/light/dark, stored locally). Mobile also has the **Connected Accounts** screen for linking Google/GitHub/Microsoft/Facebook.

---

## Admin & Moderation

The web `/admin` area. Every action here is gated to Admin/Moderator and writes an audit-log entry.

- **Dashboard** — counts of users, issues, and reports.
- **Reports queue** — lists user-reported content to uphold, dismiss, or delete.
- **Issue moderation** — walks issues through resolve/reopen/delete.
- **User moderation** — ban/unban, restrict, role changes (routed through a single role-sync chokepoint so the role enum and identity claims never drift), and delete.
- **Cities admin** — manages the city list.
- **AI suggestions** — surfaces (mostly rule-based) recommendations: priority upgrades, stale-issue nudges, duplicate warnings, moderation hints — that an admin can act on.
- **Audit logs** — browsable, filterable, and exportable to CSV, with a 3-year auto-expiry.

> One gap worth knowing: the web app *reviews* content reports but has no end-user "report this content" button — those `ContentReport` records aren't created anywhere in the current web or API code (looks like a planned/mobile-side feature).

---

## Analytics & AI

**Health reports** — A civic-health scorecard per city (or global): resolution rates, response times, hazard density, a 0–100 score. Viewable on demand, and also mailed out as a weekly digest by a background job.

**Heatmaps** — A city map that plots issue clusters/hotspots. (Mobile reuses the regular issues list to render its pins rather than a dedicated endpoint.)

**AI issue analysis** — When an issue is viewed and has no analysis yet, it's queued; a background worker calls OpenAI to classify category/severity/keywords/tags, with a keyword-based fallback if the AI is unavailable. Duplicate detection is always done locally against open issues in the same city.

**AI form helpers** — On the report form: draft suggestions (can even read your photo), the duplicate-check hint, and natural-language → filter translation for search.

**Reverse geocoding** — The map pin's coordinates are turned into a real street address + matched city via OpenStreetMap's Nominatim service (results cached in memory).

---

## Behind-the-scenes / system flows

**App startup** — On boot the app runs collection-name migrations, seeds *reference data only* (cities, tags) and database indexes on every start, regenerates the leaderboards so they're never empty, and — in production — logs a critical warning if no admin exists and audits any role-claim drift. Demo issues are only seeded on a fresh **non-production** database. Versioned migrations run under a Mongo advisory lock so rolling deploys don't race each other.

**Admin bootstrap CLI** — Because prod doesn't auto-seed an admin, the first admin is created by running the app with `--bootstrap-admin --email … --password …`, which creates the account, assigns the role, and exits without starting the web server.

**Media pipeline** — An uploaded photo is validated (type/size), pushed to **Cloudinary** first, and if that's not configured it falls back to local disk (generating a thumbnail). Each file is stored once and reference-counted, so it's only deleted when the last issue/comment pointing at it is gone.

**Email pipeline** — Real SMTP in production, a console logger in dev. Emails fire on registration/confirmation, password reset, and the weekly health-report digest.

**Background jobs** — Three of them: the **issue-analysis queue** (drains queued issues to the AI worker so a slow API never blocks a request), **leaderboard regeneration** (cron-scheduled: weekly Monday 2am, monthly on the 1st, all-time daily), and the **weekly health-report emailer** (Sundays 8am UTC).

**Cross-cutting** — A global exception handler (JSON errors for `/api/*`, friendly error pages for the web), per-endpoint rate limiting (stricter on auth/login), output caching with ETag/304 support, response compression, and the dual cookie-vs-JWT auth setup that lets one API serve both front-ends.

---

## Gotchas

A few things that are easy to misread:

- **"Login" doesn't create the account** — registration does; login only authenticates.
- **Anonymous reporting is an account setting, not a per-report toggle** — it's read from the user's profile at the moment an issue, comment, or hazard is created.
- **A couple of mobile screens (the Cities directory and Tag-detail page) are built and routable but currently have no in-app button pointing at them.**
- **There's no user-facing "report this content" flow** — the moderation queue consumes `ContentReport` records that nothing in the current web/API code creates yet.
