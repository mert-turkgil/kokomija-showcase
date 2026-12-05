# Kokomija: an online clothing shop, built end to end

A complete e-commerce site for a Polish clothing brand: the storefront shoppers use, and a staff panel for a team
that rarely works on a computer. I designed, built, tested and deployed it, and I run it.

**Live:** [kokomija.com](https://kokomija.com). As of December 2026 the shop's team is loading its catalogue ahead of launch.

**Contact:** [LinkedIn](https://www.linkedin.com/in/mert-turkgil/)

<p align="center">
  <img src="media/wardrobe.webp" width="100%" alt="The home page's 3D wardrobe: the pointer moves across the door and the garments sway">
</p>
<p align="center"><sub>The home page: the categories hang in a 3D wardrobe (Three.js with a small cloth simulation). The shop's staff choose what hangs in it.</sub></p>

| Summary | |
|---|---|
| **Role** | Sole developer: product design, UI, back end, tests, CI, hosting and operations |
| **Stack** | ASP.NET Core MVC on .NET 10, Entity Framework Core, SQL Server, Stripe, Sass, Three.js |
| **Size** | About 58,000 lines of C# and 15,000 of Razor in four projects; 48 controllers, 31 of them for the staff panel |
| **Tests** | 762 automated tests (xUnit), plus a browser test of the payment path that runs in CI against a fresh database |
| **Speed** | Lighthouse on a phone, live site: **100** performance on the home, category, product and article pages; SEO 100 |
| **Access** | WCAG 2.1 A/AA rules (axe-core) and a keyboard walk on 18 pages, at phone and desktop widths |
| **Languages** | Polish and English throughout, including the staff panel and e-mails |

---

## Highlights

- **A home page you can touch.** The categories hang in a 3D wardrobe with cloth physics: garments sway as the pointer
  moves past. Phones show a photo first and load the 3D only after the first scroll or touch, so it doesn't slow the page down.
- **A staff panel for people who aren't "computer people".** It opens on *"What do you want to do?"* with large task cards.
  Pages start with a three-step *"How does it work?"*, and adding a product takes six short steps.
- **Payments with Stripe, from test to live without typing anything twice.** The team builds the whole shop in Stripe's test
  mode. On the switch to real payments, the shop copies every product, coupon and delivery rate over by itself.
- **Shipping labels without a carrier website.** InPost labels are ordered from the staff panel, by hand or by the shop itself
  minutes after payment.
- **An FAQ that answers like a chat.** Shoppers pick a topic or type a question, and the answer comes straight from the
  shop's FAQ. It runs without any AI service, and without JavaScript it falls back to a contact link.
- **Fast, and kept fast.** Each page loads only its own CSS. Icons are trimmed to the 135 in use, and photos come in five
  WebP sizes. The build fails if a file grows past its size budget.

---

## The storefront

<table>
  <tr>
    <td width="50%"><img src="media/listing.webp" alt="Product listing with filters by size and colour"></td>
    <td width="50%"><img src="media/product.webp" alt="Product page with pack sizes, colours and sizes"></td>
  </tr>
  <tr>
    <td><sub>Listing: filters by size and colour, sorting, pages of 24.</sub></td>
    <td><sub>Product: sold in packs of 1, 3, 6 or 10, with the price per piece; each size and colour has its own stock.</sub></td>
  </tr>
  <tr>
    <td><img src="media/cart.webp" alt="Cart with delivery options and progress to free delivery"></td>
    <td><img src="media/home-dark.webp" alt="The home page in dark mode"></td>
  </tr>
  <tr>
    <td><sub>Cart: delivery choices with their times, and how much more for free delivery.</sub></td>
    <td><sub>Dark mode follows the device and can be switched by hand.</sub></td>
  </tr>
</table>

<p align="center">
  <img src="media/faq-assistant.webp" width="100%" alt="The FAQ assistant: a topic, a question and a typed question answered in the page">
</p>
<p align="center"><sub>The FAQ page: pick a topic, pick a question, or type one. The full list of questions follows below the chat.</sub></p>

<p align="center">
  <img src="media/phone-home.webp" width="24%" alt="Home page on a phone">
  <img src="media/phone-product.webp" width="24%" alt="Product page on a phone">
  <img src="media/phone-menu.webp" width="24%" alt="The menu on a phone">
  <img src="media/phone-faq.webp" width="24%" alt="FAQ assistant on a phone">
</p>
<p align="center"><sub>On a phone: home, product, the menu, the FAQ assistant.</sub></p>

**More that shoppers get:**
- Sign-in by e-mail, or with Google, Facebook or Apple. Saved favourites, order history, and receipts as PDF.
- Coupons, timed promotions, and a welcome discount for new customers.
- Returns started from the account, with photos, within the 14-day window.
- Product data that Google can read: a product group with one offer per size and colour, delivery times, the return policy,
  and ratings only from real reviews. The sitemap includes photos and both languages.

---

## The staff panel

The people who run the shop pack parcels and answer customers. They don't want to learn software. The panel is built
around what they came to do, in their words, and it works the same way on a phone.

![The staff panel's start page: "What do you want to do?" with eight task cards and a first-steps checklist](media/admin-start.webp)

<table>
  <tr>
    <td width="50%"><img src="media/admin-product-edit.webp" alt="Editing a product, one section at a time"></td>
    <td width="50%"><img src="media/admin-promotion.webp" alt="Creating a promotion with one-tap choices"></td>
  </tr>
  <tr>
    <td><sub>A product is edited one section at a time: name, price, photos, sizes and stock, barcodes, size chart.</sub></td>
    <td><sub>A promotion in three choices: how much off, on what, for how long. No dates to type.</sub></td>
  </tr>
  <tr>
    <td><img src="media/admin-products.webp" alt="Product list with search, filters and a barcode scanner"></td>
    <td><img src="media/admin-start-dark.webp" alt="The staff panel in dark mode"></td>
  </tr>
  <tr>
    <td><sub>Products: find one by name, code or barcode, or scan it with the phone's camera.</sub></td>
    <td><sub>Dark mode in the panel too.</sub></td>
  </tr>
</table>

<p align="center">
  <img src="media/admin-stripe.webp" width="80%" alt="The Stripe panel: test mode, what Stripe knows, and a sync button">
</p>
<p align="center"><sub>Payments: what Stripe already knows, and one button that checks everything and adds what's missing.</sub></p>

<p align="center">
  <img src="media/phone-admin-start.webp" width="24%" alt="The staff panel's start page on a phone">
  <img src="media/phone-admin-products.webp" width="24%" alt="The product list on a phone">
</p>

**What else the team can do from the panel:**
- **Orders:** pack and send orders, refunds, cancellations and returns, each with the e-mail the customer gets.
- **In-shop sales:** a QR code the customer scans to pay on their own phone.
- **Shop content:** the home page's banner and wardrobes, the menu, a blog with a safe rich-text editor, a newsletter.
  The English version of each text is filled in by machine translation and can be corrected by hand.
- **Money:** earnings for today, the week, the month, the year or all time, with an Excel export.
- **Team:** roles with their own permissions, and a history of who changed what.
- **Company data:** the company's details are filled in from its tax number (NIP), using Poland's public VAT register.

---

## How it's built

```mermaid
flowchart LR
  subgraph WebUI["Kokomija.WebUI"]
    C["Controllers and Razor views<br/>storefront and staff panel"]
    W["Background workers<br/>labels, payouts, reports, photo sizes"]
  end
  B["Kokomija.Business<br/>pricing, coupons, orders,<br/>shipping, Stripe, images"]
  D["Kokomija.DataAccess<br/>EF Core, migrations"]
  E["Kokomija.Entities"]
  SQL[("SQL Server")]
  C --> B
  W --> B
  B --> D --> SQL
  D --> E
  B --> E
  B -.-> S["Stripe<br/>Checkout, webhooks"]
  B -.-> I["InPost ShipX<br/>labels"]
  B -.-> T["DeepL<br/>translation"]
  B -.-> V["Polish VAT register<br/>company data"]
  C -.-> CF["Cloudflare Turnstile<br/>bot check"]
```

**Money is handled carefully.**
- Every price, discount and refund is computed on the server, in one place, and tested.
- The Stripe API version is pinned, and webhooks are verified and logged.
- The browser test in CI starts the shop on an empty SQL Server and fills a cart in Chrome. It signs in and opens Stripe's
  payment page, then reads the payment session back from Stripe and checks that it charges exactly what the cart showed.
  It runs on Stripe's test keys only.

**Speed is a budget, not a one-off.**
- **CSS:** one small base stylesheet for every page, then a file per page. Only the Bootstrap parts in use are compiled
  (base CSS went from 536 KB to 142 KB).
- **Icons:** Font Awesome is trimmed to the 135 icons in use, so the icon fonts went from 249 KB to 18 KB. CI fails when the
  code uses an icon that isn't in the set.
- **Photos:** five WebP widths are made at upload with SkiaSharp, and served with `srcset` and fixed dimensions.
- **Database:** product cards for a list come from one batched query, and the catalogue is cached in memory until staff
  change something.
- **Checks:** CI checks every CSS and script file against its size limit, and a weekly Lighthouse run checks the live site.

**Safety and privacy**
- **Secrets:** none are in the code. They live in the server's configuration and in GitHub's secret store.
- **Browser headers:** a strict Content Security Policy and HSTS.
- **Content and forms:** blog content goes through HtmlSanitizer, forms have a bot check, and staff can't do more than
  their role allows.
- **Backups:** encrypted every night.

**Tested where it matters**
- **Unit tests:** 762 xUnit tests cover pricing, coupons and promotions, stock, refunds, returns, Stripe events, shipping
  rules, structured data, safe HTML, staff roles and more.
- **Visual checks:** for larger changes, pictures of every page group at 320 to 1920 px, in light and dark, compared pixel
  by pixel before and after.

---

## Running it locally

You need the .NET 10 SDK, SQL Server (Developer edition or LocalDB) and Node.js 22. The build installs the npm packages
and compiles the Sass by itself.

Create `src/Kokomija.WebUI/appsettings.Development.json` (it is git-ignored) with your own values:

```json
{
  "ConnectionStrings": { "DefaultConnection": "Server=.;Database=KokomijaDev;Trusted_Connection=True;TrustServerCertificate=True" },
  "RootUser":  { "Email": "root@example.test",  "Password": "<a strong password>", "FirstName": "Root",  "LastName": "User" },
  "AdminUser": { "Email": "admin@example.test", "Password": "<a strong password>", "FirstName": "Admin", "LastName": "User" },
  "Stripe": { "SecretKey": "<your Stripe test secret key>", "PublishableKey": "<your Stripe test publishable key>" }
}
```

```bash
dotnet run --project src/Kokomija.WebUI    # creates the database, seeds the two staff accounts, opens on http://localhost:5090
dotnet test                                # the 762 tests
```

Carrier labels, machine translation and the bot check stay off until their keys are added, and the staff panel shows
what is missing.

---

## About this repository

This is a read-only snapshot of the private working repository, taken on 5 December 2026 as a single commit. Internal
notes, deployment scripts and hosting configuration are not included, and the snapshot holds no keys or passwords.

The code is shown for viewing only. No licence is granted, and all rights are reserved. The Kokomija name, logo and
product photos belong to the shop.

If you'd like to talk about the project, you can reach me on [LinkedIn](https://www.linkedin.com/in/mert-turkgil/).
