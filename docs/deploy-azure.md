# Deploying Aether to Azure

Last checked: 2026-12-20, against learn.microsoft.com and azure.microsoft.com.

The facts most likely to go stale are: the Free (F1) App Service limits, the Azure SQL
Database free offer's monthly allowance, the Azure free account terms, Blob Storage prices
(Stage 2.5 says on what date they were read), portal menu names
(Microsoft renames blades often), and which .NET versions App Service offers. Every limit
below links to the page it came from; re-check those pages if this document is more than a
few months old. Anything marked **unverified** is something I could not confirm on an
official page: check it before relying on it.

---

## What you'll end up with

- Aether running at an address like `https://aether-web-<random>.<region>.azurewebsites.net`,
  over HTTPS, signed in as you, with sign-up closed.
- Your notes in an Azure SQL database that Azure backs up for you (seven days of
  point-in-time restore).
- Uploaded files kept either on the web app's own disk (free) or in Azure Blob Storage
  (pennies a month): your choice, laid out in [Stage 2.5](#25-choose-where-uploaded-files-live).
- Aether installed as an app on your PC (its own window and taskbar icon) and on your iPhone
  home screen.
- A total bill of $0, with two caveats you should understand before you start: the free
  tiers are slow to wake up after a quiet spell, and on a pay-as-you-go subscription
  "$0" depends on you choosing the free options exactly as described here (see
  [What the free tier costs you](#what-the-free-tier-costs-you)).

## Decisions already made

These were decided before this guide was written. The guide follows them and doesn't
reopen them.

| Decision | What it means here |
| --- | --- |
| Hosting: **Azure App Service, Free (F1) tier** | The web app runs on Microsoft's shared machines at no cost, with daily CPU limits and no custom domain. |
| Database: **Azure SQL Database free offer** | One serverless database with a monthly free allowance, set to pause (not bill) when the allowance runs out. |
| Start cost: **$0** | Nothing in this guide should create a billable resource. |
| Sign-up: **`Registration:Open`**, false by default | To create your own account on the live site you switch it on, sign up, and switch it off straight away (Stage 5). |
| Custom domain: **later, by moving to Azure Container Apps** | Only a short note in [Later](#later); this guide doesn't cover the move. |
| Uploaded files: **where they live is open** | The app can now store uploads. Either the web app's own disk (free) or Azure Blob Storage (pennies). This one is **your decision**: Stage 2.5 lays out both. |
| Migrations: **not applied when the app starts** | You apply them yourself, before deploying the code that needs them (Stage 3). |

## Before you deploy — code changes needed

I read `Program.cs`, `appsettings*.json`, `Aether.csproj`, `launchSettings.json`, the
account pages and, since the app learned to store uploaded files, the file storage code
(`FileEndpoints.cs`, `FileStorageSetup.cs`, `LocalFileStorage.cs`,
`AzureBlobFileStorage.cs`) with production in mind.

**Required for uploading several files at once: one new file, already added.** For
everything else the app should start and work without code changes on the Windows App Service this guide uses,
provided you supply the connection string as configuration (Stage 2). That is the one
setting that exists only in `appsettings.Development.json` today, so without it the app
starts but fails on its first database call.

**Done on 2026-12-20 (a new file, `Aether/web.config`): raise IIS's request size limit.** On Windows
App Service your app runs behind IIS, and IIS's request filtering refuses any request body
larger than `maxAllowedContentLength` **before the app sees it**. The default is 30,000,000
bytes, "approximately 28.6MB"
([IIS reference](https://learn.microsoft.com/en-us/iis/configuration/system.webserver/security/requestfiltering/requestlimits/)).
A request that goes over is rejected with HTTP 404.13
([ASP.NET Core file uploads](https://learn.microsoft.com/en-us/aspnet/core/mvc/models/file-uploads?view=aspnetcore-10.0)).
(That IIS page lists the same refusal as substatus `413.1` "Content Length Too Large"; the
upload article says 404.13, so expect either.) A single 25 MB file fits, but
`POST /api/v1/files` accepts up to 10 files of 25 MB in one request, about 251 MB, so a
multi-file upload would fail. The endpoint raises ASP.NET Core's own limits for itself, but
Microsoft is explicit that doing so "does **not** bypass the IIS module-level
`maxAllowedContentLength` limit" (same article), so the IIS limit needs its own change.

`Aether/web.config` (next to `Aether.csproj`) is already in the repo with this content,
plus a comment explaining it. Nothing to do here except know it exists:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <system.webServer>
    <security>
      <requestFiltering>
        <requestLimits maxAllowedContentLength="268435456" />
      </requestFiltering>
    </security>
  </system.webServer>
</configuration>
```

No change to `Aether.csproj` is needed. A `web.config` in the project is the starting point
for the one `dotnet publish` generates: the SDK adds the ASP.NET Core Module settings and
"doesn't modify IIS configuration settings in the file"
([web.config reference](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/web-config?view=aspnetcore-10.0)).
I checked this on a copy of the project: the published `web.config` contained the
`requestLimits` line above plus the generated `<handlers>` and `<aspNetCore ...>` entries.
Stage 4 repeats that check on your real publish. Locally, under Kestrel, the file is
ignored.

**Where 268435456 comes from:** 256 MiB. The endpoint's largest request is
`MaxFileBytes × 10 + 1 MiB` = 10 × 26,214,400 + 1,048,576 = 263,192,576 bytes (the formula
is in `FileEndpoints.cs`), so the limit must be at least that. If you ever raise
`Storage:MaxFileBytes`, raise this number to match. The attribute is an unsigned integer
([IIS reference](https://learn.microsoft.com/en-us/iis/configuration/system.webserver/security/requestfiltering/requestlimits/));
I did not find its maximum on that page.

Also on the app's side, Microsoft documents a second 30,000,000-byte default,
`IISServerOptions.MaxRequestBodySize`, for in-process hosting (same file-uploads article).
The endpoint's own `RequestSizeLimit` setting overrides that one, so nothing more is
needed for it.

Things that are already right and why they matter:

- `Registration:Open` is `false` in `appsettings.json`, so the live site starts with sign-up
  closed.
- The sign-in page calls `PasswordSignInAsync(..., lockoutOnFailure: true)`, so password
  guessing on the public internet locks the account after repeated failures.
- `UseHttpsRedirection` and `UseHsts` need the app to know that the original request was
  HTTPS, even though App Service's front end decrypts it and passes it on as plain HTTP.
  Microsoft's proxy documentation says apps calling these two "put a site into an infinite
  loop if deployed to an Azure Linux App Service ... or behind any other reverse proxy
  besides IIS", unless forwarded headers are switched on
  ([proxy and load balancer docs](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0#forward-the-scheme-for-linux-and-non-iis-reverse-proxies)).
  On **Windows** App Service the app runs behind IIS, so no change is needed. This is one
  of the reasons the guide picks Windows.
- Data Protection keys (which encrypt the login cookie) are stored by App Service
  automatically in a persistent folder, so restarts and deployments don't sign you out
  ([Data Protection defaults](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/default-settings?view=aspnetcore-10.0)).
  Stage 6 checks this.

**Recommended (small, not blocking):**

1. **Don't publish `appsettings.Development.json`.** `dotnet publish` copies it into the
   output (I checked a Release publish). It is ignored in production, but if anyone ever
   sets `ASPNETCORE_ENVIRONMENT=Development` on the live site, which Microsoft's own
   troubleshooting pages suggest for seeing detailed errors, that file switches
   `Registration:Open` to `true` and sign-up opens to the world. Add this to
   `Aether/Aether.csproj`:

   ```xml
   <ItemGroup>
     <Content Update="appsettings.Development.json" CopyToPublishDirectory="Never" />
   </ItemGroup>
   ```

2. **Optional: send app logs to App Service on Windows.** On Windows App Service your
   `ILogger` output doesn't reach the portal's log stream unless the app adds the Azure App
   Service logging provider: the NuGet package `Microsoft.Extensions.Logging.AzureAppServices`
   and one line in `Program.cs`, `builder.Logging.AddAzureWebAppDiagnostics();`
   ([ASP.NET Core logging: Azure App Service](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/logging/?view=aspnetcore-10.0)).
   Without it you still have the startup log described in
   [When something goes wrong](#when-something-goes-wrong), which covers the failure you're
   most likely to hit.

**Later (a code change this guide doesn't make):** connection retries for the paused
database. See [The first request after a quiet spell fails](#3-the-first-request-after-a-quiet-spell-fails).

**A check, not a code change:** deploy only a commit where the migrations match the model.
From the repo root, `dotnet ef migrations has-pending-model-changes --project Aether` must
say there are no changes. Otherwise the code expects tables the database doesn't have.

---

## Azure words used in this guide

Each of these is explained again where it first matters; this table is for coming back to.

| Term | What it is, in terms you already know |
| --- | --- |
| **Subscription** | The billing account that resources belong to. Every resource costs (or doesn't cost) money against one subscription. |
| **Resource group** | A folder for resources. Deleting the group deletes everything in it, which makes it the easy way to clean up. |
| **Region** | The data centre location, such as "West Europe" or "East US". Keep the app and the database in the same region so every query doesn't cross a continent. |
| **App Service plan** | The machine (or share of a machine) your web apps run on, and what you pay for. Its *pricing tier* (here **Free F1**) sets the limits. |
| **Web app** (App Service app) | Your site, running on a plan. Roughly an IIS site that Microsoft manages. |
| **Kudu / SCM site / Advanced Tools** | A companion admin site for each web app (its address has `.scm.` in it), with a file browser and a command prompt on the app's machine. Open it from the portal: web app > **Development Tools** > **Advanced Tools** > **Go**. |
| **App settings / Connection strings** | Configuration that App Service passes to your app as environment variables. They override `appsettings.json`. |
| **Logical SQL server** | Not a VM: a named endpoint (`<name>.database.windows.net`) that holds logins, firewall rules and databases. You never patch it. |
| **Serverless (compute tier)** | A database that scales its CPU up and down with load, bills per second of CPU use, and pauses itself when idle. |
| **Firewall rule** | An allowed IP address range for the SQL server. Nothing can connect until a rule allows it. |
| **Storage account / container** | A storage account is a named endpoint (`<name>.blob.core.windows.net`) that holds your Blob Storage data; a container inside it is like a top-level folder. Only needed if you pick Blob Storage in 2.5. |
| **Microsoft Entra ID** | Microsoft's identity service (formerly Azure Active Directory). Your Azure sign-in is an Entra account. |
| **Managed identity** | An Entra identity that Azure creates for a resource, such as your web app, so it can sign in to other Azure services without a password. |
| **Azure CLI (`az`)** | The command-line tool for Azure. Anything in the portal can also be done with it. |

---

## Prerequisites

### An Azure subscription

How much protection you have against surprise bills depends on the kind of subscription.
Read [What the free tier costs you](#what-the-free-tier-costs-you) before choosing; the
short version:

- **A Visual Studio subscription with monthly Azure credit** (often provided by employers)
  has a *spending limit* switched on by default: when the credit runs out, Azure disables
  the resources instead of billing you. This is the safest choice if you have one.
- **The Azure free account** gives $200 of credit for 30 days and also has a spending limit.
  After 30 days you have to upgrade to pay-as-you-go to keep anything running.
- **Pay-as-you-go** has no spending limit. The two resources in this guide are still free,
  but nothing stops a mistake (such as picking a paid plan) from billing you.

Sources: [spending limit](https://learn.microsoft.com/en-us/azure/cost-management-billing/manage/spending-limit),
[Azure free account](https://azure.microsoft.com/en-us/pricing/purchase-options/azure-account).

### Tools on your PC

Run each check in PowerShell. You need:

1. **The .NET 10 SDK.** `dotnet --list-sdks` should list a `10.0.x` SDK.
2. **The EF Core command-line tool.** `dotnet ef --version`. If it reports an older version
   than the EF packages in `Aether.csproj` (currently 10.0.16) it still works but prints a
   warning; update it with `dotnet tool update --global dotnet-ef`.
3. **The Azure CLI.** Install it with `winget install --exact --id Microsoft.AzureCLI`
   ([install guide](https://learn.microsoft.com/en-us/cli/azure/install-azure-cli-windows)),
   open a new terminal, then run `az version`. Version 2.48.1 or later is needed for
   deployment to work with the default security settings (Stage 4 explains why).
4. **SQL Server Management Studio (SSMS)**, or another tool that runs T-SQL scripts
   containing `GO` separators, such as `sqlcmd`. The migration script in Stage 3 contains
   `GO` lines.

### A password manager entry

You'll create two passwords: the SQL server administrator's and the app's own database
user's. Generate long random ones (24+ characters). Avoid `;`, `'` and `"` in them: they
have special meaning in connection strings and are the commonest cause of "login failed"
when the password is actually right.

### A clean commit to deploy

Deploy from a commit, not from whatever happens to be in your working tree, so you always
know which code is live. On the branch you're deploying:

```powershell
git status                      # nothing uncommitted
dotnet build Aether.sln
dotnet test
dotnet ef migrations has-pending-model-changes --project Aether
```

---

## Stage 0 — Put a tripwire on spending (5 minutes)

Do this first, because it can take up to 48 hours to become available on a new
subscription.

A **budget** in Azure Cost Management sends you an email when costs pass an amount you
choose. It does **not** stop anything or cap spending; it's an alarm, not a limit. Costs
also reach it late: cost data typically lags 8–24 hours and budgets are evaluated once a
day ([budgets tutorial](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/tutorial-acm-create-budgets)).

1. In the [Azure portal](https://portal.azure.com), search for **Subscriptions** and open
   yours.
2. Select **Cost Management** > **Budgets** > **Add**.
3. Name it `aether-any-spend`, reset period **Monthly**, amount **1** (in your billing
   currency). The tutorial doesn't state a minimum amount; if the portal refuses 1, use the
   smallest amount it accepts.
4. Add an alert condition on **Actual** cost at **100%**, and another on **Forecasted** cost
   at **100%**, with your email address. Select **Create**.

If this email ever arrives, something billable exists. Go to the resource group and look
for anything other than the two resources this guide creates.

---

## Stage 1 — Create the resources

You'll create three things in one resource group: a free database (with its logical
server), and a free App Service plan with one web app on it. The steps use the portal so you
can see what each option is; the equivalent CLI commands follow each step for when you want
to repeat it.

Pick **one region** for everything. Choose one near you. To check that it offers the free
App Service tier, run `az login` and then `az appservice list-locations --sku F1 --output table`
([quickstart](https://learn.microsoft.com/en-us/azure/app-service/quickstart-dotnetcore)).

### 1.1 Create the resource group

1. Portal search: **Resource groups** > **Create**.
2. Subscription: yours. Resource group: `rg-aether`. Region: your chosen region.
3. **Review + create** > **Create**.

CLI: `az group create --name rg-aether --location <region>`

### 1.2 Create the free database and its server

Microsoft's current route to the free offer is the Azure SQL hub
([free tier page](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier)):

1. Go to [aka.ms/azuresqlhub](https://aka.ms/azuresqlhub). In **Create a database**, select
   **Start free**.
2. On the **Basics** tab:
   - **Subscription**: yours. **Resource group**: `rg-aether`.
   - **Database name**: `aether`.
   - **Server**: select **Create new**. Give it a name that is unique across Azure, such as
     `aether-sql-<something>`; it becomes `<server-name>.database.windows.net`. Location:
     your chosen region.
   - **Authentication method**: choose **Use SQL authentication**. Set the **Server admin
     login** (for example `aetheradmin`) and the admin password from your password manager.
     (Why SQL authentication rather than Entra: see
     [How the app signs in to the database](#how-the-app-signs-in-to-the-database).)
3. Check the **Cost summary** card on the right: it should show an estimated cost of zero.
4. **Review + create** > **Create**. It takes a few minutes.

**Check the setting that protects you.** Open the database (SQL databases > `aether`) and
go to **Settings** > **Compute + storage**. Confirm the free offer is applied and that the
behaviour when the free limit is reached is **Auto-pause the database until next month**.

The other choice, **Continue using database for additional charges**, keeps the database
online and bills you at normal rates once the monthly allowance is used. **You can't switch
back from it**, so never select it while you want $0
([free tier: considerations](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier#considerations-and-limitations)).

If the wizard offers paid extras, decline them. In particular, the standard Create SQL
Database flow has a **Security** page where "you can choose to start a free trial of
Microsoft Defender for SQL"
([create a database](https://learn.microsoft.com/en-us/azure/azure-sql/database/single-database-create-quickstart)),
and Defender is "free for the first 30 days" and then "automatically charged"
([Defender pricing](https://azure.microsoft.com/en-us/pricing/details/defender-for-cloud/)).
Don't start that trial. (**Unverified** whether the "Start free" flow shows that page at
all; it uses default settings and a zero cost summary.)

CLI equivalent (from the same page; the `--use-free-limit true` part is what makes it free,
and without it you create a billable database):

```powershell
az sql server create --name <server-name> --resource-group rg-aether --location <region> --admin-user aetheradmin --admin-password "<admin password>"
az sql db create --name aether --server <server-name> --resource-group rg-aether --edition GeneralPurpose --family Gen5 --capacity 2 --compute-model Serverless --use-free-limit true --free-limit-exhaustion-behavior AutoPause
```

(Typing a password on the command line leaves it in your shell history. The portal avoids
that.)

### 1.3 Create the App Service plan and the web app

1. Portal search: **App Services** > **Create** > **Web App**.
2. **Basics** tab:
   - **Resource group**: `rg-aether`.
   - **Name**: for example `aether-web`. The portal adds a random suffix to make the address
     unique, giving something like `aether-web-<hash>.<region>-01.azurewebsites.net`
     ([unique default hostnames](https://learn.microsoft.com/en-us/azure/app-service/reference-dangling-subdomain-prevention)).
   - **Publish**: **Code**.
   - **Runtime stack**: **.NET 10 (LTS)**.
   - **Operating System**: **Windows**. (Why: see below.)
   - **Region**: the same region as the database.
   - **App Service Plan**: **Create new**, name it `asp-aether`.
   - **Pricing plan**: change it to **Free F1**. The portal may preselect a paid plan
     (Microsoft's own quickstart uses a paid Premium plan), so check this field carefully.
3. **Database** tab, if shown: don't create a database here. You already have one, and this
   option can create a paid one.
4. **Deployment** tab: leave continuous deployment **disabled**. You'll deploy from your PC
   first (Stage 4) and set up GitHub Actions later.
5. **Monitoring** (or **Monitor + secure**) tab: set **Enable Application Insights** to
   **No** for now. Microsoft documents it as "on by default" for .NET apps on App Service
   ([monitoring overview](https://learn.microsoft.com/en-us/azure/azure-monitor/app/codeless-overview)).
   It's useful, but it creates further resources (an Application Insights resource and a
   Log Analytics workspace) whose data is billed per GB beyond a free 5 GB a month
   ([Azure Monitor pricing](https://azure.microsoft.com/en-us/pricing/details/monitor/)),
   so it isn't part of the $0 plan. (The tab's exact name and default state in today's
   wizard are **unverified**; check it.)
6. **Review + create**. On the review page check: pricing plan **Free F1**, OS **Windows**,
   runtime **.NET 10**. Then **Create**.
7. When it finishes, **Go to resource**. On **Overview**, note the **Default domain**. This
   guide calls it `<default-domain>`.

CLI equivalent (Windows is the default when you don't pass `--is-linux`). Note that
CLI-created apps get the plain `<app-name>.azurewebsites.net` address, so `<app-name>`
must be unique across Azure:

```powershell
az appservice plan create --name asp-aether --resource-group rg-aether --sku F1
az webapp create --name <app-name> --resource-group rg-aether --plan asp-aether --runtime "DOTNET:10"
```

**Why Windows rather than Linux.** Both offer .NET 10 on the free tier
([quickstart](https://learn.microsoft.com/en-us/azure/app-service/quickstart-dotnetcore)).
Windows is the better fit for this app as it stands:

- HTTPS redirection works without extra configuration (see
  [Before you deploy](#before-you-deploy--code-changes-needed)). On Linux you would add the
  app setting `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
- The startup-failure tools in
  [When something goes wrong](#when-something-goes-wrong) (event log, Kudu console,
  stdout log) are documented for Windows.

The costs of the choice: the Free tier on Windows runs your app as a **32-bit** process
([App Service limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits)),
which matters only if you publish self-contained (Stage 4 explains why you shouldn't), and
your `ILogger` output doesn't reach the log stream without the optional logging package.

---

## Stage 2 — Configure

### 2.1 Web app settings: WebSockets, affinity, HTTPS

Blazor Server keeps a live connection open between the browser and the server. It works
best over **WebSockets**, which App Service has **off** by default. Without them, Blazor
falls back to *long polling* (repeated HTTP requests), which Microsoft describes as having
higher latency and lower reliability. Microsoft's Blazor hosting guide says to switch
WebSockets on and keep **session affinity** on
([Blazor on App Service](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/server/?view=aspnetcore-10.0#azure-app-service)).
Session affinity (also called ARR affinity) sends each browser back to the same server
instance; with the single instance F1 gives you it makes no difference today, but it's
required the moment there is more than one.

1. Open the web app. Select **Settings** > **Configuration** > **General settings**.
2. Set:
   - **Web sockets**: **On**.
   - **Session affinity**: **On** (the default; just confirm).
   - **HTTPS Only**: **On**. Microsoft's pages disagree about whether this is on by default
     for new apps, so set it explicitly. It makes App Service redirect any `http://`
     request to `https://` before it reaches the app.
   - **Minimum inbound TLS version**: leave at **1.2** (the default,
     [TLS overview](https://learn.microsoft.com/en-us/azure/app-service/overview-tls)).
   - **Platform**: leave at **32 Bit**. **Always On** is not available on Free.
3. Select **Save** and confirm. Saving restarts the app.

CLI:

```powershell
az webapp config set --resource-group rg-aether --name <app-name> --web-sockets-enabled true
az webapp update --resource-group rg-aether --name <app-name> --https-only true
```

HTTPS itself needs no work: the default `*.azurewebsites.net` address is covered by a
Microsoft certificate automatically
([TLS overview](https://learn.microsoft.com/en-us/azure/app-service/overview-tls)).

### 2.2 Database firewall: let the app and your PC in

The logical SQL server refuses every connection until a **firewall rule** allows it. You
need two kinds of access: from the web app, and from your PC (to run the migration script
and SSMS).

1. Open the SQL server (SQL servers > `<server-name>`), then **Security** > **Networking**.
2. On the **Public access** tab, set **Public network access** to **Selected networks**.
   Firewall rules appear only with that setting
   ([connectivity settings](https://learn.microsoft.com/en-us/azure/azure-sql/database/connectivity-settings)).
3. Under firewall rules, select **Add your client IP** (the exact label may say "client
   IPv4 address"). This adds your PC's current public address.
4. Tick **Allow Azure services and resources to access this server**.
5. **Save**.

**What step 4 actually allows**, so you can decide knowingly: it lets connections in from
*all* of Azure, "including services running in other customers' subscriptions"
([firewall docs](https://learn.microsoft.com/en-us/azure/azure-sql/database/firewall-configure)).
Microsoft notes it is "more permissive than what most customers want"
([network access controls](https://learn.microsoft.com/en-us/azure/azure-sql/database/network-access-controls-overview)).
Someone on Azure would still need a valid login and password to get in.

I recommend it for the first deployment anyway, because the alternative is fiddly on the
free tier and the real protection is the long random passwords and the least-privilege app
user (2.3). The tighter alternative, for when you want to practise it:

- Leave step 4 unticked and instead add a firewall rule for each of the web app's possible
  outbound IP addresses. Find them on the web app's **Properties** page under **Additional
  Outbound IP Addresses**, or with
  `az webapp show --resource-group rg-aether --name <app-name> --query possibleOutboundIpAddresses --output tsv`
  ([outbound IPs](https://learn.microsoft.com/en-us/azure/app-service/overview-inbound-outbound-ips)).
  On F1 these addresses are shared with other customers' apps on the same infrastructure,
  so this narrows access rather than closing it, and they can change if you change pricing
  tier.

Your home IP address probably changes from time to time. When SSMS suddenly can't connect
and the error names an IP address that isn't allowed, add your new address (step 3) and
delete the old rule.

### 2.3 Create the app's own database user

The app shouldn't connect as the server administrator. If its connection string ever
leaked, an admin login could drop every table. Instead, create a **contained database
user**: a user with a password that exists only inside the `aether` database, with
permission to read and write rows but not to change the schema. Azure SQL Database supports
these ([contained database users](https://learn.microsoft.com/en-us/sql/relational-databases/security/contained-database-users-making-your-database-portable)).
The app never needs to change the schema, because migrations are applied separately with
the admin login (Stage 3).

1. In SSMS, connect:
   - **Server name**: `<server-name>.database.windows.net`
   - **Authentication**: **SQL Server Authentication**, login `aetheradmin` and the admin
     password.
   - **Encryption**: **Mandatory** (or **Strict**), with **Trust server certificate**
     unticked.
   - Under **Options** > **Connection Properties**, set **Connect to database** to `aether`.
     A contained user has to be created in the user database, not in `master`.

   The first connection may fail with "database is not currently available" (error 40613):
   that is the database waking up from its automatic pause. Wait a minute and try again.

2. Open a new query window on the `aether` database and run, with the second password from
   your password manager:

   ```sql
   CREATE USER aether_app WITH PASSWORD = '<app password>';
   ALTER ROLE db_datareader ADD MEMBER aether_app;
   ALTER ROLE db_datawriter ADD MEMBER aether_app;
   ```

3. **Disconnect SSMS when you're done.** An open connection stops the database from
   pausing and uses up the free allowance
   ([free tier: considerations](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier#considerations-and-limitations)).

### How the app signs in to the database

There are two realistic options:

- **A SQL login with a password in the connection string** (what this guide does). Simple,
  works the same from your PC and from App Service, and easy to debug. The secret lives
  only in App Service configuration, which is encrypted at rest
  ([configure an App Service app](https://learn.microsoft.com/en-us/azure/app-service/configure-common)),
  and in your password manager. Nothing secret goes in the repo.
- **A managed identity.** The web app gets an Entra identity and signs in with a token, so
  there is no password to leak or rotate. It's the better long-term answer, but it needs
  more moving parts: an Entra admin on the SQL server, `CREATE USER [<app-name>] FROM
  EXTERNAL PROVIDER` run while signed in with Entra, an `Authentication=Active Directory ...`
  connection string, and possibly an extra NuGet package depending on the
  `Microsoft.Data.SqlClient` version that EF Core brings in (version 7 moved Entra
  authentication into `Microsoft.Data.SqlClient.Extensions.Azure`)
  ([managed identity tutorial](https://learn.microsoft.com/en-us/azure/app-service/tutorial-connect-msi-sql-database),
  [SqlClient Entra authentication](https://learn.microsoft.com/en-us/sql/connect/ado-net/sql/azure-active-directory-authentication)).

For a first deployment, get the app working with the SQL login, then move to a managed
identity as a separate, later exercise ([Later](#later)), changing one thing at a time.

### 2.4 Give the app its connection string

`Program.cs` reads `builder.Configuration.GetConnectionString("DefaultConnection")`, which
looks up the configuration key `ConnectionStrings:DefaultConnection`. Locally that comes
from `appsettings.Development.json`. In Azure it comes from App Service:

1. Open the web app. Select **Settings** > **Environment variables** > **Connection
   strings** > **Add**.
2. **Name**: `DefaultConnection`
3. **Value** (one line; replace the two placeholders):

   ```text
   Server=tcp:<server-name>.database.windows.net,1433;Initial Catalog=aether;Persist Security Info=False;User ID=aether_app;Password=<app password>;MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;
   ```

   This is the shape of the ADO.NET connection string the portal shows under the
   database's **Settings** > **Connection strings**, with the app user filled in.
4. **Type**: **SQLAzure**. Leave **Deployment slot setting** unticked.
5. **Apply**, then **Apply** again on the Environment variables page, and confirm the
   restart.

**How it reaches the app:** App Service passes it to the app as the environment variable
`SQLAZURECONNSTR_DefaultConnection`, and ASP.NET Core's environment variable configuration
turns that prefix into `ConnectionStrings:DefaultConnection`, overriding anything in
`appsettings.json`
([App Service connection strings](https://learn.microsoft.com/en-us/azure/app-service/configure-common#configure-connection-strings),
[ASP.NET Core configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-10.0)).

**Don't add any other settings now, apart from the file storage ones in 2.5.** In
particular don't set `ASPNETCORE_ENVIRONMENT`:
left unset, the app runs as Production, which is what you want. Never set it to
`Development` on the live site, even though Microsoft's troubleshooting page suggests it
for seeing detailed errors: it shows exception details to anyone, and (unless you make
recommended change 1) it loads `appsettings.Development.json`, which opens sign-up.
`Registration:Open` comes from `appsettings.json` (false) until Stage 5.

### 2.5 Choose where uploaded files live

**This one is your decision.** Aether keeps a file's name, owner and size in the database
and the file's bytes in a separate store, chosen by the setting `Storage:Provider`. The
database row holds only an opaque key. If you set nothing,
the app uses `Local` with the folder `App_Data/files` inside the app's own folder, **which
is the one choice that loses your files** (see below). So set one of the two routes now.

The two settings both routes share, if you want to change them: `Storage__MaxFileBytes`
(25 MB per file) and `Storage__UserQuotaBytes` (1 GB per user, trashed files included).

#### Route A: the web app's own disk (free)

`Storage__Provider` is `Local` (the default). The question is only which folder.

**Which folders survive.** Microsoft's description of the Windows file system: the `%HOME%`
directory (on Windows, `D:\home`) "maps to a content share in Azure Storage dedicated for
that app", and because the files aren't stored locally "they're persistent across app
restarts". `%SystemDrive%\local` is temporary and is **not** persistent across restarts
([operating system functionality](https://learn.microsoft.com/en-us/azure/app-service/operating-system-functionality)).

**Does a deployment wipe the default folder? Assume yes.** The default `App_Data/files`
resolves to `D:\home\site\wwwroot\App_Data\files`, which is exactly where Stage 4's zip
deploy unpacks your app. Microsoft says zip deployment unpacks into that path and lists
"Deletion of files left over from a previous deployment" among its features
([zip deploy](https://learn.microsoft.com/en-us/azure/app-service/deploy-zip)). Your zip
has no `App_Data` folder in it, so by that description your uploads are "left over" and go.
The page doesn't discuss uploaded data and I haven't run the experiment, so I can't say it
would happen every time (**unverified**); the sensible assumption is that it would. Microsoft's
own upload advice agrees: "Do **not** persist uploaded files in the same directory tree as
the app" ([file uploads](https://learn.microsoft.com/en-us/aspnet/core/mvc/models/file-uploads?view=aspnetcore-10.0)).

**The fix:** point the setting at a folder under `D:\home` but outside `site\wwwroot`. In
**Settings** > **Environment variables** > **App settings** > **Add**:

| Name | Value |
| --- | --- |
| `Storage__Provider` | `Local` |
| `Storage__LocalPath` | `D:\home\data\aether-files` |

then **Apply**, **Apply**, confirm. The app accepts an absolute path as it is
(`FileStorageSetup.cs`) and creates the folder on the first upload. `data` isn't a folder
App Service sets up; it's simply a new folder under the persistent `%HOME%`. CLI:

```powershell
az webapp config appsettings set --resource-group rg-aether --name <app-name> --settings Storage__Provider=Local "Storage__LocalPath=D:\home\data\aether-files"
```

**The limits, honestly:**

- **1 GB, shared with everything else.** The Free tier's storage is 1 GB for the whole app
  ([limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits)):
  the app itself (about 86 MB published), logs and your uploads. When the **Filesystem**
  quota is exceeded, "any write operation fails", including writes to logs
  ([quotas](https://learn.microsoft.com/en-us/azure/app-service/web-sites-monitor)). Aether's
  own per-user quota (1 GB) is bigger than the room you actually have, so lower it, for
  example `Storage__UserQuotaBytes` = `734003200` (700 MB), so the app refuses an upload
  before the disk fills.
- **No backups.** Scheduled backups aren't available on Free (see
  [What the free tier costs you](#app-service-free-f1)), so a deleted or corrupted folder is
  gone. Backups below explains the manual copy.
- **One machine.** On Free there is a single instance, so it doesn't matter today.
  (Microsoft says that under `%HOME%`, if an app runs on several instances, they all see the
  same files, so a later scale-out wouldn't split your uploads; the temporary
  `%SystemDrive%\local` is the one that isn't shared. Source: the same
  [operating system page](https://learn.microsoft.com/en-us/azure/app-service/operating-system-functionality).)
- **Downloads count against bandwidth.** Aether streams every download through the app, and
  the Free tier caps **outgoing** bandwidth at 165 MB a day
  ([quotas](https://learn.microsoft.com/en-us/azure/app-service/web-sites-monitor)); over it,
  the whole app returns 403 until midnight UTC. That is true of both routes.

#### Route B: Azure Blob Storage (pennies a month)

Blob Storage is Azure's file store for "objects". Aether keeps one blob per file, in one
**private** container. The app creates that container itself the first time it needs it
(`AzureBlobFileStorage.cs` calls `CreateIfNotExistsAsync` with no public access), so you
**don't** create a container by hand; you create the storage account and give the app its
connection string.

**What it costs.** Prices are per the
[Blob Storage pricing page](https://azure.microsoft.com/en-us/pricing/details/storage/blobs/),
whose price cells didn't render for me, so I read the same figures from Microsoft's public
Azure Retail Prices API (`prices.azure.com/api/retail/prices`, service "Storage", product
"General Block Blob v2", SKU "Hot LRS") on **2026-12-20**, in US dollars:

| | West Europe | East US |
| --- | --- | --- |
| Data stored, hot LRS, per GB-month (first 50 TB) | $0.0196 | $0.0208 |
| Write operations, per 10,000 | $0.054 | $0.05 |
| Read operations, per 10,000 | $0.0043 | $0.004 |

So **5 GB costs about $0.10 a month** ($0.098 in West Europe, $0.104 in East US), and
**20 GB about $0.40**. Operations are pennies: Aether uploads in 4 MB pieces
(`AzureBlobFileStorage.cs`), so a 25 MB file is roughly 8 write operations, and 1,000
such files cost about 4 cents in writes. With Aether's default 1 GB quota, one user can't
store more than about 2 cents' worth. Other regions differ; check the page for yours. I did
not look up data-transfer (egress) prices; the 165 MB/day bandwidth cap on the web app
limits downloads to a few GB a month regardless.

**The free allowance.** The Azure free account's list of 12-month free services doesn't
include Blob Storage on the page I could read
([Azure free account](https://azure.microsoft.com/en-us/pricing/purchase-options/azure-account)),
and the dedicated [free services](https://azure.microsoft.com/en-us/pricing/free-services)
page didn't render its list for me. A web search summary says the first-12-months
allowance is 5 GB of locally redundant hot block storage with 20,000 reads and 10,000
writes a month, for new Azure customers only. I couldn't confirm that from a page I read in
full, so treat it as **unverified**, and don't plan around it. **After the 12 months**,
Microsoft says services you still use "continue to run and you'll be billed for them at
pay-as-you-go rates" (free account page), which for you is the table above. The Stage 0
budget (1 in your currency) won't fire at a few cents; it will if the storage ever passes
about 50 GB, or anything else bills.

**Steps.** Sources: [create a storage account](https://learn.microsoft.com/en-us/azure/storage/common/storage-account-create),
[manage access keys](https://learn.microsoft.com/en-us/azure/storage/common/storage-account-keys-manage).
(I didn't verify the CLI flags for creating a storage account, so this part is portal-only.)

1. Portal search: **Storage accounts** > **Create**.
2. **Basics** tab:
   - **Resource group**: `rg-aether`. **Region**: the same region as the web app.
   - **Storage account name**: 3 to 24 characters, lowercase letters and numbers only, unique
     across Azure, for example `aetherfiles<digits>`.
   - **Preferred storage type**: **Blob storage or Azure Data Lake Storage Gen 2**.
   - **Performance**: **Standard**. **Redundancy**: **Locally-redundant storage (LRS)**, the
     cheapest: it keeps copies in one data centre only. (The exact wording of the option in
     today's wizard is **unverified**; pick the one that says LRS. A geo-redundant option
     replicates to another region and costs more.)
3. **Advanced** tab:
   - Leave **Enable hierarchical namespace** off, and SFTP and NFS off.
   - **Access tier**: **Hot** (the default).
   - Under **Security**, untick **Allow enabling anonymous access on individual
     containers**. Microsoft recommends this for security, and Aether never needs anonymous
     reads: every download goes through its own signed-in endpoint.
   - Leave **Enable storage account key access** ticked. It's the default, and the app signs
     in with the key in the connection string. (Microsoft recommends Entra ID with managed
     identities instead; Aether doesn't support that yet, the same trade-off as for the
     database.)
4. **Networking** tab: leave the defaults. You can't narrow access to the web app on the Free
   tier (its outbound addresses are shared), so the key is what protects the data.
5. **Review + create** > **Create**, then **Go to resource**.
6. Left menu, **Security + networking** > **Access keys** > **Show keys**. Under **key1**,
   next to **Connection string**, select **Copy**. Treat it like a password: anyone with it
   has full access to every file. Put it in your password manager.
7. Web app > **Settings** > **Environment variables** > **App settings** > **Add**, three
   times:

   | Name | Value |
   | --- | --- |
   | `Storage__Provider` | `AzureBlob` |
   | `Storage__Azure__ConnectionString` | the connection string you copied |
   | `Storage__Azure__Container` | `files` |

   The third is optional: `files` is the default. Use **App settings**, **not**
   **Connection strings**: that tab's values arrive under `ConnectionStrings:<name>` (Stage 2.4
   shows how), and the app reads `Storage:Azure:ConnectionString`, a plain setting.
   **Apply**, **Apply**, confirm the restart. If the connection string is missing the app
   refuses to start and says which setting to fix (`FileStorageSetup.cs`); that shows as the
   500.30 in [problem 1](#1-http-error-50030--aspnet-core-app-failed-to-start).
8. After Stage 6's upload check, the storage account's **Data storage** > **Containers**
   should list `files`, which the app created.

**Never commit the connection string** or put it in `appsettings.json`.

#### Which one, and moving later

**My recommendation: Blob Storage.** It costs about 2 cents a month at Aether's default
quota and about 10 cents for 5 GB, survives every deployment without a special folder, can't
fill the web app's 1 GB disk, and keeps uploads out of the app's quota and its failure
modes. The costs are one more resource to manage, a key to guard, and "$0" becoming "a few
cents". If an exact $0 matters more to you than any of that, Route A is a fine choice for a
small vault, **provided** you use the `D:\home\data\...` path and keep a manual copy
(Backups). It's your call.

**Switching later is a copy, not a conversion.** The database row stores only the key
`{userId}/{fileId}`, and both stores use that key unchanged: the disk store writes the file
`<root>\{userId}\{fileId}`, the blob store names the blob `{userId}/{fileId}`
(`IFileStorage.cs`, `LocalFileStorage.cs`, `AzureBlobFileStorage.cs`). So copy the
contents of the folder into the container root, then change the settings:

```powershell
azcopy copy 'C:\temp\aether-files\*' 'https://<storage-account>.blob.core.windows.net/files' --recursive --exclude-pattern '*.tmp'
```

(`*.tmp` are half-written leftovers the disk store may leave; no key ends in `.tmp`.) The
`azcopy copy` syntax with a trailing `\*` and `--recursive` is from Microsoft's
[upload with AzCopy](https://learn.microsoft.com/en-us/azure/storage/common/storage-use-azcopy-blobs-upload)
page, which also covers signing in. AzCopy writes into a container that already exists, so
for the copy you have to create `files` first: in the portal, **Data storage** >
**Containers** > **+ Container**, with **Public access level** left at private, or with
`azcopy make 'https://<storage-account>.blob.core.windows.net/files'` (same page). Getting
the files out of `D:\home\data\aether-files` onto your PC: the Kudu file browser, or a
download of that folder; whether Kudu offers a one-click zip of a large folder is
**unverified**. Copy first, switch the settings second, and check a few downloads before
deleting the originals.

---

## Stage 3 — Create the database schema

The app doesn't run migrations when it starts, by design, so the empty `aether` database
needs its tables before the app can do anything. EF Core gives you three realistic ways to
apply migrations to a production database
([applying migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)):

| Option | How | Verdict for you |
| --- | --- | --- |
| **Idempotent SQL script** | `dotnet ef migrations script --idempotent` writes a `.sql` file that checks the `__EFMigrationsHistory` table and applies only the migrations that are missing. You read it, then run it in SSMS. | **Recommended now.** You see exactly what will change before it changes, which is also the best way to learn what your migrations do. Microsoft recommends scripts "when the SQL must be reviewed". |
| `dotnet ef database update --connection "..."` | Runs the migrations straight from your PC. | Quick, but no review step, and the admin connection string ends up in your shell history. Microsoft says this approach "isn't ideal for managing production databases". |
| **Migration bundle** | `dotnet ef migrations bundle` builds a single `.exe` that applies migrations, with no SDK or source needed. | Microsoft's recommendation for **automated** deployment. Adopt it when you move to GitHub Actions. |

Steps:

1. At the commit you're deploying, from the repo root:

   ```powershell
   dotnet ef migrations script --idempotent --project Aether --output $env:TEMP\aether-schema.sql
   ```

   Keep the script out of the repo; it's regenerated each time.
2. Open the file and read it. Each migration is wrapped in `IF NOT EXISTS (...)` checks
   against `__EFMigrationsHistory`, and it is separated into batches by `GO` lines. That's
   why it needs SSMS or `sqlcmd`. The portal's own **Query editor** isn't documented to
   handle `GO` (**unverified** either way), so don't use it for this.
3. In SSMS, connect as `aetheradmin` to the `aether` database (as in 2.3), open the script
   (**File** > **Open** > **File**), check the database drop-down in the toolbar says
   `aether`, and **Execute**.
4. Check the result:

   ```sql
   SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;
   ```

   It should list the same migrations as `dotnet ef migrations list --project Aether` (that
   command also tries to connect to your local database to show which are applied; the
   names are what matter here).
5. Disconnect SSMS.

**On every later deployment** that includes a new migration: generate the idempotent script
again (it skips what's already applied), read it, and run it **before** deploying the new
code. That order works as long as migrations only add things. If a migration ever removes
or renames a column the old code still uses, you'll need to split it across two
deployments; deal with that when it happens.

---

## Stage 4 — Deploy the app

This guide uses **zip deploy with the Azure CLI**: you publish the app on your PC, zip the
output, and upload it. It's exact, repeatable, works the same in a script, and is close to
what a GitHub Actions workflow will do for you later. With zip deploy, App Service treats the zip as ready to
run and doesn't try to build anything, and it restarts the app afterwards
([zip deploy](https://learn.microsoft.com/en-us/azure/app-service/deploy-zip)).

**Framework-dependent, not self-contained.** A *framework-dependent* publish (the default)
contains only your app and its NuGet packages, and uses the .NET 10 runtime that App
Service already has installed and keeps patched. A *self-contained* publish bundles a
runtime for one specific processor type. Don't use it here: the Free tier runs your app as
a 32-bit process, so a self-contained `win-x64` build won't load, and you'd be taking on
runtime patching yourself.

1. Sign in and check you're on the right subscription:

   ```powershell
   az login
   az account show --output table
   ```

2. Publish to a clean folder and zip its **contents** (not the folder itself):

   ```powershell
   $out = "$env:TEMP\aether-publish"
   if (Test-Path $out) { Remove-Item $out -Recurse -Force }
   dotnet publish Aether\Aether.csproj --configuration Release --output $out
   Compress-Archive -Path "$out\*" -DestinationPath "$env:TEMP\aether.zip" -Force
   ```

   (Starting from an empty folder matters: leftovers from an older publish would end up in
   the zip.)

   Before zipping, check that the upload size limit from
   [Before you deploy](#before-you-deploy--code-changes-needed) made it into the published
   `web.config`:

   ```powershell
   Select-String -Path "$out\web.config" -Pattern maxAllowedContentLength
   ```

   It should print the `requestLimits` line. If it prints nothing, `Aether\web.config` is
   missing or wasn't saved, and multi-file uploads will fail.

3. Deploy:

   ```powershell
   az webapp deploy --resource-group rg-aether --name <app-name> --src-path "$env:TEMP\aether.zip" --type zip
   ```

   `<app-name>` is the web app's resource name (the one in the portal's resource list, e.g.
   `aether-web`), not the full domain.

4. Open `https://<default-domain>/`. The first request after a deployment is slow while the
   app starts. You should land on the Aether sign-in page.

**Why no publishing password is involved:** new App Service apps have "basic
authentication" (the old username-and-password publishing credentials) disabled by default.
`az webapp deploy` signs in with your Entra account instead, from Azure CLI 2.48.1 onwards
([disable basic auth](https://learn.microsoft.com/en-us/azure/app-service/configure-basic-auth-disable)).
Leave basic authentication off.

**Alternative: Visual Studio's Publish.** Right-click the Aether project > **Publish** >
**Azure** > **Azure App Service (Windows)** > select `aether-web` > **Finish** > **Publish**
([quickstart](https://learn.microsoft.com/en-us/azure/app-service/quickstart-dotnetcore?pivots=development-environment-vs)).
It does the same thing. With basic authentication off it needs Visual Studio 2022 17.12 or
later. If it offers to configure the database, apply migrations on publish, or add "service
dependencies", decline: those duplicate what Stages 2 and 3 did deliberately.

---

## Stage 5 — Create your account

Sign-up is controlled by `Registration:Open`. On App Service you set it as an **app
setting** named `Registration__Open`: the double underscore stands for the `:` in the
configuration key and works on both Windows and Linux.

1. Web app > **Settings** > **Environment variables** > **App settings** > **Add**. Name
   `Registration__Open`, value `true`. **Apply**, **Apply**, confirm. (Changing app
   settings restarts the app
   ([configure an App Service app](https://learn.microsoft.com/en-us/azure/app-service/configure-common)).)
2. Open `https://<default-domain>/Account/Register` and create your account (12 characters
   or more for the password).
3. **Straight away**, delete the `Registration__Open` setting (select it > **Delete**), then
   **Apply**, **Apply**, confirm. While it's on, anyone who finds the page can sign up.
4. Check it's closed: `https://<default-domain>/Account/Register` should say **Sign-up is
   closed.**, and the sign-in page should no longer show "No account yet? Create one".
5. Optional check in SSMS (as admin): `SELECT Id, Email FROM AspNetUsers;` should list only
   you. If anyone else is there, delete them.

CLI equivalents:

```powershell
az webapp config appsettings set --resource-group rg-aether --name <app-name> --settings Registration__Open=true
az webapp config appsettings delete --resource-group rg-aether --name <app-name> --setting-names Registration__Open
```

---

## Stage 6 — Check it works

Work through these in order. Each one checks a specific piece of the setup.

1. **HTTPS.** `http://<default-domain>/` redirects to `https://`, and the browser shows the
   padlock.
2. **Sign in and use it.** Sign in with "Keep me signed in" ticked, create a folder and a
   note, type something, wait for the autosave, reload: the note is still there. That proves
   the connection string, firewall, app user and schema.
3. **WebSockets.** Open the browser's developer tools (F12) > **Network**, filter by
   **WS**, and reload. You should see a request to `_blazor?id=...` with status **101**
   (switching protocols). In the **Console** there should be no warning saying "Failed to
   connect via WebSockets, using the Long Polling fallback transport".
4. **Staying signed in across a restart.** In the portal, web app > **Overview** >
   **Restart**. Wait a minute, reload Aether: you should still be signed in. To see why,
   open **Development Tools** > **Advanced Tools** > **Go** (this is Kudu), then **Debug
   console** > **CMD**, and look in `D:\home\ASP.NET\DataProtection-Keys`: there should be a
   `key-<guid>.xml` file. That folder is on persistent storage, which is what keeps you
   signed in.
5. **The app manifest.** Open `https://<default-domain>/manifest.webmanifest`: you should
   see the JSON. In developer tools > **Application** > **Manifest**, the name, icons and
   "standalone" display should show with no errors.
6. **Quota headroom.** Web app > **App Service plan** > **Quotas** shows today's CPU,
   memory and bandwidth use against the Free limits
   ([quotas](https://learn.microsoft.com/en-us/azure/app-service/web-sites-monitor)).
7. **Free database allowance.** Database > **Overview** shows **Free monthly vCore
   amount**. Selecting it opens a chart of what's left. From that chart you can create an
   alert rule on **Free amount remaining**, at no cost, for example when it drops below
   10,000 vCore seconds (10%)
   ([free tier: track usage](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier)).
8. **Uploading one file.** In Aether's Files page, upload a small file (an image or a PDF
   of a few hundred KB). It should appear in the list and open again. If you chose Blob
   Storage, the storage account's **Data storage** > **Containers** now lists `files`.
9. **Uploading several files at once.** Select **at least three files totalling more than
   30 MB** (for example three 12 MB files) in one go. All three should be stored. This is
   the check for the IIS limit: if it fails with "413", "404.13" or "Not Found", the
   `web.config` change didn't reach the server (see
   [problem 9](#9-an-upload-fails-with-413-or-40413)). A single 25 MB file alone doesn't
   test it, because that fits under IIS's default.
10. **Files survive a deployment.** Redeploy (Stage 4 again, or at least
    `az webapp deploy ...` with the same zip), then open the file from step 8. It should
    still open. On the disk route this is the check that proves `Storage__LocalPath` points
    outside `wwwroot`; do it **before** you upload anything you care about.

---

## Stage 7 — Install it as an app

The site now has a web app manifest (`wwwroot/manifest.webmanifest`), icons
(`wwwroot/icons/`) and the matching tags in `Components/App.razor`. They are served as
plain static files, so they work on the sign-in page before you sign in. No service worker
is involved: Edge, Chrome and Safari no longer require one for installation (see the notes
at the end of this section).

### On your PC (Edge or Chrome)

1. Open `https://<default-domain>/` and sign in.
2. **Edge:** select the **App available** icon in the address bar, or **Settings and more**
   (…) > **Apps** > **Install this site as an app**. **Chrome:** select the install icon
   in the address bar, or the ⋮ menu > **Cast, save, and share** > **Install page as
   app**. Menu wording shifts between browser versions; look for "Install".
3. Confirm the name **Aether** and select **Install**.

You get a separate window with no address bar, a dark title bar (from the manifest's
`theme_color`, `#16161d`) and the indigo "A" icon on the taskbar and in the Start menu. It
shares sign-in cookies with that browser profile, so you stay signed in. Uninstall it from
the app window's own menu, or from the browser's apps page.

### On your iPhone (Safari)

1. Open `https://<default-domain>/` in Safari.
2. Tap **Share** > **Add to Home Screen**. The name should be **Aether** and the icon the
   indigo "A" (from `icons/apple-touch-icon.png`).
3. On iOS 26 and later, make sure **Open as Web App** is on (it is by default). Tap **Add**.

Opening it from the home screen gives a full-screen app without Safari's address bar. Home
screen web apps generally keep their own cookies separate from Safari, so expect to sign
in once inside the app. (**Unverified** on an Apple page; it's how iOS has behaved.)

### What to expect from an installed Blazor Server app

It is still the website: it needs a connection, and every click goes to the server. When
you switch away (especially on the iPhone, which suspends background apps quickly) the live
connection drops. Coming back, Blazor shows a reconnecting overlay and usually rejoins. If
the app was unloaded in the meantime (after 20 idle minutes on Free), it can't rejoin and
you'll need to reload; on the PC press F5 or Ctrl+R in the app window, on the iPhone close
and reopen it.

### Notes: what the browsers require today

- **Chrome and Edge** need HTTPS, a manifest with `name` or `short_name`, 192 px and 512 px
  icons, `start_url`, and `display` set to `standalone` (or `fullscreen`, `minimal-ui`,
  `window-controls-overlay`). A service worker is not required
  ([MDN: making PWAs installable](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Guides/Making_PWAs_installable),
  [web.dev install criteria](https://web.dev/articles/install-criteria)). Microsoft's Edge
  documentation says "A Progressive Web App (PWA) doesn't need to have a service worker for
  Microsoft Edge to be able to install the app"
  ([Edge PWA docs](https://learn.microsoft.com/en-us/microsoft-edge/progressive-web-apps/how-to/)).
- **iOS Safari**: before iOS 26, a home screen site opened as a web app if it had "the
  correct `meta` tag or Web Application Manifest `display` value"; from iOS 26, "every
  website added to the Home Screen opens as a web app" by default
  ([WebKit blog, "News from WWDC25: WebKit in Safari 26 beta"](https://webkit.org/?p=16993)).
  So the manifest is enough and the old `apple-mobile-web-app-capable` tag wasn't added.
  According to Maximiliano Firtman's iOS
  compatibility notes ([firt.dev](https://firt.dev/notes/pwa-ios/); not an Apple page), a
  `<link rel="apple-touch-icon">` overrides the manifest icons, which is why that icon is a
  full-bleed square with no transparency (iOS rounds the corners itself and turns
  transparency black). The same notes list `apple-mobile-web-app-status-bar-style` as
  replaced by `theme-color` (so it wasn't added) and `apple-mobile-web-app-title` as
  replaced by the manifest's `name`. The title tag was kept anyway, because the sign-in
  page's own title is "Sign in — Aether" and the tag makes sure the home screen label is
  "Aether".

---

## When something goes wrong

### Where the logs are

- **Log stream** (web app > **Monitoring** > **Log stream**, or
  `az webapp log tail --resource-group rg-aether --name <app-name>`): shows what App Service
  writes to `D:\home\LogFiles`. Turn on what you want to see first in **Monitoring** >
  **App Service logs**: **Application logging (Filesystem)** switches itself off after 12
  hours; **Web server logging** gives the raw HTTP log
  ([diagnostic logs](https://learn.microsoft.com/en-us/azure/app-service/troubleshoot-diagnostic-logs)).
  Your own `ILogger` messages appear there only once the app uses the App Service logging
  provider (recommended change 2 at the top).
- **Diagnose and solve problems** (web app left menu): Microsoft's guided diagnostics,
  including the **Application Events** log, where startup crashes are recorded.
- **Kudu** (**Development Tools** > **Advanced Tools** > **Go**): file browser and command
  prompt on the app's machine. **Tools** > **Diagnostic dump** downloads all of
  `D:\home\LogFiles` as a zip.

### 1. "HTTP Error 500.30 – ASP.NET Core app failed to start"

The app crashed during startup (in `Program.cs`, before it could serve anything). Find the
exception, in this order
([troubleshoot ASP.NET Core on App Service](https://learn.microsoft.com/en-us/aspnet/core/test/troubleshoot-azure-iis?view=aspnetcore-10.0)):

1. **Application Events:** **Diagnose and solve problems** > **Diagnostic Tools** >
   **Support Tools** > **Application Events**. Look for entries from **IIS AspNetCoreModule
   V2**. Microsoft warns that many startup errors don't produce anything useful here, so
   move on if it's unhelpful.
2. **Run the app by hand in Kudu.** In the Kudu **Debug console** > **CMD**:

   ```text
   cd d:\home\site\wwwroot
   dotnet .\Aether.dll
   ```

   (That's the 32-bit form, which is what Free uses.) The exception prints straight to the
   console.
3. **The ASP.NET Core Module stdout log.** In Kudu, edit `site\wwwroot\web.config`: set
   `stdoutLogEnabled="true"` and `stdoutLogFile="\\?\%home%\LogFiles\stdout"`, save, then
   reload the site. A `stdout_*.log` file appears in `D:\home\LogFiles`. **Turn it off
   again afterwards**: the file has no size limit, and your next deployment overwrites
   `web.config` anyway.

Likely causes for this app: a self-contained or `win-x64` publish on the 32-bit worker
(the error code may differ slightly from 500.30; republish framework-dependent), or an
exception in service registration.

### 2. The "reconnecting" overlay, or the app feels sluggish

- **Check WebSockets** (Stage 6, step 3). If the console shows the Long Polling fallback
  warning, **Web sockets** is off in **Configuration** > **General settings**.
- **The F1 WebSocket cap.** The Free tier allows **5** concurrent WebSocket connections per
  instance ([App Service limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits)).
  Each open Aether tab or installed-app window holds one. With the PC app, a couple of
  browser tabs and the phone you can reach 5. What happens to the sixth isn't documented
  (**unverified**: probably a refused WebSocket and a fallback to long polling, or a failed
  connection). Close tabs you aren't using.
- **The app was unloaded.** Free has no **Always On**, so the app is unloaded after 20
  minutes without requests, and the next request waits for it to start again
  ([configure an App Service app](https://learn.microsoft.com/en-us/azure/app-service/configure-common)).
  The server-side state of your page is gone, so the overlay can't rejoin; reload. Whether
  an open WebSocket alone counts as activity that keeps the app loaded is **unverified**.

### 3. The first request after a quiet spell fails

The free database pauses itself after **15 minutes** of inactivity; that delay is
fixed ([free tier](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier#considerations-and-limitations)).
The first connection to a paused database wakes it up **and fails** with error **40613**,
"Database '...' on server '...' is not currently available. Please retry the connection
later". Resuming generally takes under a minute
([auto-pause and resume](https://learn.microsoft.com/en-us/azure/azure-sql/database/serverless-tier-auto-pause-resume),
[common errors](https://learn.microsoft.com/en-us/azure/azure-sql/database/troubleshoot-common-errors-issues)).

What you'll most likely see in Aether (I worked this out from the code; I haven't watched it
happen): signing in shows the generic error page ("An error occurred while processing your
request"), or, on an already open page, the "An unhandled error has occurred. Reload" bar.
Wait a minute and reload; it should then work.

Combine that with the app's own 20-minute unload and the first visit of the morning is
slow: the app starts, then the database wakes.

**The proper fix is a code change for later:** turn on EF Core's retrying execution
strategy so the app retries 40613 and similar transient errors by itself. Its defaults are 6
retries with delays growing to at most 30 seconds, enough to ride out a resume
([connection resiliency](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency),
[`EnableRetryOnFailure` defaults](https://learn.microsoft.com/en-us/dotnet/api/microsoft.entityframeworkcore.infrastructure.sqlserverdbcontextoptionsbuilder.enableretryonfailure)):

```csharp
options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure());
```

One catch to deal with at the same time: with retries on, EF refuses user-started
transactions ("The configured execution strategy 'SqlServerRetryingExecutionStrategy' does
not support user-initiated transactions"). Aether currently calls `BeginTransactionAsync`
in `FolderService`, `TrashService` and `NoteIndex`; each of those blocks has to be wrapped
in `context.Database.CreateExecutionStrategy().ExecuteAsync(...)` as the resiliency page
shows.

**If the database stays unavailable all day,** it isn't the 15-minute pause: you've used
the month's free allowance and it is paused until the 1st of next month. Check **Free
monthly vCore amount** on the database Overview. Waiting is the $0 answer; switching to
"Continue using database for additional charges" is permanent and billed.

### 4. Signed out after every restart or deployment

On this setup that shouldn't happen (Stage 6, step 4). If it does:

- Check `D:\home\ASP.NET\DataProtection-Keys` in Kudu. If the folder is empty or the key
  file changes on every restart, keys aren't being persisted; note what changed recently
  (for example, code that calls `AddDataProtection()` with a different storage location).
- If you didn't tick **Keep me signed in**, the login cookie is a session cookie and goes
  when the browser (or installed app) closes. That's expected.
- In future: deployment slots (not on Free) have separate key folders, so a slot swap signs
  you out; and Azure Container Apps does **not** keep keys for you. The move there will
  need keys stored in Blob Storage
  ([Blazor hosting: Container Apps](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/server/?view=aspnetcore-10.0#azure-container-apps)).

### 5. Quota exceeded on F1: HTTP 403

If the app goes over the Free tier's CPU (3 minutes in any 5 minutes, or 60 minutes per
day) or bandwidth (165 MB per day) quota, App Service **stops the app** and every request
gets **HTTP 403** until the quota resets. The 5-minute quota resets every 5 minutes; the
daily CPU and bandwidth quotas reset at midnight UTC. Going over the memory quota stops the
app temporarily
([quotas](https://learn.microsoft.com/en-us/azure/app-service/web-sites-monitor),
[limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits)).
Check **App Service plan** > **Quotas** to see which one you hit. Opening and downloading
uploaded files counts toward the bandwidth quota, so a big download can use up most of a
day's 165 MB on its own.

For one person this is unlikely. A first visit downloads roughly 250 KB of compressed
scripts and styles (measured from a local build; mostly the editor and the Blazor script),
and repeat visits reuse the browser cache because those files have fingerprinted names.

### 6. You can't connect to the database from your PC

The error names your IP address and says it isn't allowed: your public IP has changed. Add
it again (Stage 2.2, step 3) and delete the old rule. If the error is 40613 instead, the
database is waking; wait a minute.

### 7. The page loads but signing in gives the error page

Check the connection string (Stage 2.4). If it's missing, the app starts normally and fails
only when it first touches the database. Use Kudu or the stdout log (item 1) to see the
exception. A message saying the connection string hasn't been initialized or specified
means it's missing; "Login failed for user 'aether_app'" means the password or user
doesn't match (check for `;` or quotes in the password).

### 8. ERR_TOO_MANY_REDIRECTS

Not expected on Windows. It means the app thinks every request is plain HTTP and keeps
redirecting to HTTPS. Add the app setting `ASPNETCORE_FORWARDEDHEADERS_ENABLED` = `true`
([proxy docs](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0#forward-the-scheme-for-linux-and-non-iis-reverse-proxies)).

### 9. An upload fails with 413 or 404.13

Uploading **one** file works but several at once fail, with the browser's developer tools
(F12 > **Network**) showing the `POST /api/v1/files` request as **413** or **404**
(IIS's own documentation lists substatus `413.1`, "Content Length Too Large", for this
refusal; the ASP.NET Core article calls it 404.13): IIS's request limit
(`maxAllowedContentLength`, default about 28.6 MB) refused the request before Aether saw
it. Microsoft documents the 404.13 symptom
([file uploads](https://learn.microsoft.com/en-us/aspnet/core/mvc/models/file-uploads?view=aspnetcore-10.0)).
Check, in this order:

1. `Aether\web.config` exists and contains the `requestLimits` line from
   [Before you deploy](#before-you-deploy--code-changes-needed).
2. The published `web.config` has it (the `Select-String` check in Stage 4), and you
   redeployed after adding it.
3. On the server: Kudu > **Debug console** > **CMD**, then
   `type d:\home\site\wwwroot\web.config`. It should show the same line. If you edited
   `web.config` in Kudu earlier (problem 1) the next deployment replaced your edit, but the
   limit comes from the project's file, so it returns with every deployment.
4. The value is at least `Storage:MaxFileBytes` × 10 + 1 MiB (263,192,576 bytes for the
   default 25 MB).

If a **single** file is refused with Aether's own message, such as "too large" or over
quota, that is the app's rule (25 MB per file, 1 GB per user), not IIS.

### 10. Uploaded files disappear after a deployment, or an upload fails with a disk error

- **Gone after deploying, on the disk route:** `Storage__LocalPath` isn't set, so files went
  into `D:\home\site\wwwroot\App_Data\files`, which zip deploy overwrites (Stage 2.5).
  Check in Kudu: `dir d:\home\site\wwwroot\App_Data` and `dir d:\home\data`. Files that were
  there are not recoverable from Azure on the Free tier (no backups). Set
  `Storage__LocalPath` as in 2.5 and re-upload from your own copies. Rows still showing in
  the Files list but failing to open mean the database remembers files whose bytes are gone;
  delete them in the app and upload them again.
- **Gone after switching to Blob Storage:** switching providers doesn't move anything. The
  database still lists the old files, but the container doesn't hold them. Copy them across
  as described at the end of 2.5, or switch back.
- **Upload fails and the web app also stops logging:** the web app's 1 GB disk is full on
  the disk route (Filesystem quota: "any write operation fails"). Check **App Service
  plan** > **Quotas**, delete files, and lower `Storage__UserQuotaBytes`.

---

## What the free tier costs you

$0, and these limits. None of them matter much for one person taking notes, but you should
know them so nothing surprises you.

### App Service Free (F1)

| Limit | Value | Source |
| --- | --- | --- |
| Price | Free ("Except for Free tier, an App Service plan carries a charge") | [pricing](https://azure.microsoft.com/en-us/pricing/details/app-service/windows/) |
| CPU | 60 CPU minutes per day, and at most 3 CPU minutes in any 5 minutes, on shared machines | [limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits), [pricing](https://azure.microsoft.com/en-us/pricing/details/app-service/windows/) |
| Memory | 1 GB | same |
| Storage | 1 GB, shared by the app (its publish output is about 86 MB), logs and, on the disk route, your uploaded files. Writes fail once it's full | same, [quotas](https://learn.microsoft.com/en-us/azure/app-service/web-sites-monitor) |
| Bandwidth | 165 MB per day | [limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits), [quotas](https://learn.microsoft.com/en-us/azure/app-service/web-sites-monitor) |
| WebSockets | 5 concurrent per instance | [limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits) |
| Instances | 1, shared | same |
| Process | 32-bit (Windows) | same |
| Always On | Not available: **the app is unloaded after 20 idle minutes** and the next visit waits for a cold start | [configure an App Service app](https://learn.microsoft.com/en-us/azure/app-service/configure-common) |
| Custom domain | **None**: only the `azurewebsites.net` address, which has HTTPS | [limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits), [TLS overview](https://learn.microsoft.com/en-us/azure/app-service/overview-tls) |
| Deployment slots, autoscale, scheduled backups | Not available | [limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits) |
| SLA | None. Microsoft says the free plan is for trials and learning and that "use of free plan for production workloads is not supported" | [pricing](https://azure.microsoft.com/en-us/pricing/details/app-service/windows/) |

### Azure SQL Database free offer

| Limit | Value | Source |
| --- | --- | --- |
| Monthly allowance, per database | 100,000 vCore seconds of compute, 32 GB of data, 32 GB of backup storage, for the lifetime of the subscription | [free tier](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier) |
| How many | Up to 10 free databases per subscription | same |
| Size | 32 GB, at most 4 vCores | [free tier FAQ](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier-faq) |
| When the allowance runs out | With **Auto-pause the database until next month**: the database is unavailable until the 1st. The alternative bills you and can't be undone | [free tier](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier#considerations-and-limitations) |
| Idle behaviour | Pauses after 15 idle minutes (fixed); the first connection afterwards fails and wakes it, usually within a minute | [free tier](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier#considerations-and-limitations), [auto-pause](https://learn.microsoft.com/en-us/azure/azure-sql/database/serverless-tier-auto-pause-resume) |
| Backups | Point-in-time restore for 7 days, locally redundant storage, no long-term retention | [free tier FAQ](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier-faq) |
| SLA | None | [free tier](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier) |

The compute allowance only drains while the database is awake, which is why leaving SSMS
connected matters. 100,000 vCore seconds is about 27.8 vCore-hours a month.

### Azure Blob Storage (only if you choose it in Stage 2.5)

Not free, but close to it. Prices read on 2026-12-20 for hot, locally redundant block blob
storage (full table and sources in [2.5](#25-choose-where-uploaded-files-live)):

| Item | Value |
| --- | --- |
| Data stored | $0.0196 per GB-month in West Europe, $0.0208 in East US: about **$0.10 a month for 5 GB** |
| Operations | About $0.054 per 10,000 writes and $0.0043 per 10,000 reads (West Europe): cents |
| Free allowance | A web search summary says 5 GB for the first 12 months, for new customers; **unverified**, and not on the free-account page I could read |
| After the first year | Pay-as-you-go rates |
| Redundancy | LRS: copies in one data centre, no second region |

### Making sure nothing bills you

Said carefully, because this is where people get caught:

- **With a spending limit** (free account, or a Visual Studio credit subscription), Azure
  disables resources when the credit runs out instead of charging your card. This is the
  only arrangement in which Azure itself guarantees you won't be billed
  ([spending limit](https://learn.microsoft.com/en-us/azure/cost-management-billing/manage/spending-limit)).
  The free account's credit lasts 30 days; after that you must move to pay-as-you-go to
  keep the resources, and pay-as-you-go has no spending limit
  ([free account](https://azure.microsoft.com/en-us/pricing/purchase-options/azure-account)).
- **On pay-as-you-go**, nothing in this guide is billable *if* the plan is **Free F1**, the
  database has the free offer with **Auto-pause the database until next month**, and you
  create nothing else. The things that would cost money are: choosing a paid App Service
  plan, choosing "Continue using database for additional charges", restoring a backup (see
  below), or adding Application Insights or other extras. **The one exception is a storage
  account, if you choose Blob Storage in Stage 2.5:** it is a deliberate, billable resource
  (about 10 cents a month for 5 GB). It only grows as you upload, and the budget below will tell you if it ever reaches 1 in your currency. If you
  choose the disk route, don't create a storage account.
- **The budget from Stage 0** is your tripwire. It alerts; it doesn't stop anything, and it
  can be a day late.
- **To stop everything at once**, delete the `rg-aether` resource group.

---

## Backups

**What Azure gives you:** the free database has automatic backups with **seven days of
point-in-time restore** (PITR), on locally redundant storage, and no long-term retention
([free tier FAQ](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier-faq)).
A point-in-time restore creates a **new** database as it was at a moment you choose; it
doesn't overwrite the existing one.

To start one: database > **Overview** > **Restore** on the toolbar
([recover using backups](https://learn.microsoft.com/en-us/azure/azure-sql/database/recovery-using-backups)).

**A restore costs money.** "The restored database is charged at normal rates, based on its
service tier and compute size" (same page), and you "can't restore or convert an existing
database to the free tier"
([free tier FAQ](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier-faq)).
Charges start when the restore completes. If you ever need one: pick the smallest
serverless size the restore page offers, read its cost summary, copy what you need back
into `aether`, and delete the restored database the same day. The Stage 0 budget will
email you about it.

**One simple manual export you control:** a BACPAC file (schema plus data in one file) on
your own disk. In SSMS, connect as `aetheradmin`, right-click the `aether` database >
**Tasks** > **Export Data-tier Application**, and save the `.bacpac` locally
([export a database](https://learn.microsoft.com/en-us/azure/azure-sql/database/database-export)).
Two caveats from that page: the export is only consistent if nothing writes during it
(so don't edit notes while it runs), and Microsoft says BACPACs "aren't intended to be used
for backup and restore". For a personal notes app, a monthly export kept off Azure is still
a sensible second copy. (The portal's own **Export** button needs a storage account, which
isn't free.)

### Uploaded files

The database backups above cover the file **list** (names, folders, sizes), **not the
files' contents**. Those live in whichever store you chose in 2.5, and that store needs its
own copy.

- **Disk route:** there is no backup. Scheduled backups aren't available on Free
  ([limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits)).
  Keep the originals of anything you care about, or periodically download
  `D:\home\data\aether-files` through Kudu's file browser (**Development Tools** >
  **Advanced Tools** > **Go** > **Debug console**).
- **Blob route:** LRS keeps copies in one data centre, which protects against a disk
  failing, not against you deleting a file. Microsoft's answer is **blob soft delete**,
  which keeps deleted or overwritten blobs for 1 to 365 days (it recommends at least 7) so
  they can be undeleted; deleted data is billed at the normal rate until the period ends
  ([soft delete](https://learn.microsoft.com/en-us/azure/storage/blobs/soft-delete-blob-overview)).
  Whether new accounts have it switched on by default, and the portal page where you set
  it (it's under the storage account's data-protection settings), I couldn't confirm: check
  the account. It doesn't protect against deleting the whole container or account. For a
  second copy off Azure, download everything with AzCopy:
  `azcopy copy 'https://<storage-account>.blob.core.windows.net/files' 'C:\backups\aether' --recursive`
  ([download with AzCopy](https://learn.microsoft.com/en-us/azure/storage/common/storage-use-azcopy-blobs-download)).
  Restoring is the same command the other way (see 2.5).

---

## Later

- **A custom domain: move to Azure Container Apps.** Free (F1) allows no custom domain.
  Container Apps supports custom domains with free managed certificates
  ([custom domains in Container Apps](https://learn.microsoft.com/en-us/azure/container-apps/custom-domains-managed-certificates)).
  Two things this guide got for free on App Service must then be done explicitly: Data
  Protection keys stored somewhere shared (Blob Storage), and session affinity switched on
  ([Blazor hosting: Container Apps](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/server/?view=aspnetcore-10.0#azure-container-apps)).
  That migration is a separate piece of work.
- **Uploaded files, if you started on the disk:** move to Azure Blob Storage when the 1 GB
  disk gets tight or you want soft delete. It's a copy, described at the end of
  [Stage 2.5](#25-choose-where-uploaded-files-live). A **managed identity** for Blob Storage
  instead of the connection string key would be a code change (Aether reads a connection
  string today); Microsoft recommends it
  ([manage access keys](https://learn.microsoft.com/en-us/azure/storage/common/storage-account-keys-manage)).
- **GitHub Actions.** The next step after deploying by hand: a workflow that builds, runs
  the tests, publishes and zip-deploys on every push to `main`. Use OpenID Connect so no
  Azure secret is stored in GitHub, which Microsoft recommends
  ([deploy with GitHub Actions](https://learn.microsoft.com/en-us/azure/app-service/deploy-github-actions)),
  and switch from the hand-run script to a migration bundle. This guide deliberately doesn't
  write the workflow.
- **Connection retries** (`EnableRetryOnFailure` plus execution strategies around the three
  transactions). See [problem 3](#3-the-first-request-after-a-quiet-spell-fails).
- **A managed identity for the database**, replacing the `aether_app` password. See
  [How the app signs in to the database](#how-the-app-signs-in-to-the-database).
- **App logs in the portal**: the optional logging provider at the top of this guide.
