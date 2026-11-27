# Getting eBay API keys (free, ~5 minutes)

GPUScout needs an eBay developer application's **App ID (Client ID)** and
**Cert ID (Client Secret)**. The keys are free; the Browse API tier included with a
new app allows 5,000 calls/day, which is far more than GPUScout needs
(~80-160 calls per full scan).

## Steps

1. Go to **https://developer.ebay.com** and click **Register** (create an eBay account
   first if you don't have one - a normal buyer account works).
2. After verifying your email/phone, log in to the developer portal.
3. Open **Application Keys** (`https://developer.ebay.com/my/keys`). You will see a
   default key set named **"YourAppName - Production"**.
4. Copy two values from the Production key set:
   - **App ID (Client ID)** - looks like `YourName-GPUScout-PRD-1234567-abcd123`
   - **Cert ID (Client Secret)** - click *Show* to reveal it. Long string.
5. In GPUScout: **Settings -> eBay API credentials**, paste both, click
   **Test connection**. It should say "Connected successfully".

No further setup is needed - GPUScout uses the OAuth *client credentials* grant
(public browsing data), so there is no user token or redirect URL to configure.

## Notes

- Keep the Cert ID private. It is stored only in your own
  `%APPDATA%\GPUScout\settings.json` on your PC.
- The **Dev ID** is not needed for the Browse API - you can ignore it.
- If you ever see `401 Unauthorized` on test connection, double-check that you copied
  the **Production** keys (not Sandbox) and that no leading/trailing spaces snuck in.
- If a scan suddenly fails with a quota error, you hit the daily call limit - check the
  **Application Keys** page (Usage tab) and reduce your scan schedule or the number of
  enabled models.

## Rate limit budgeting

One scan = one or two API calls per enabled model (page 2 is only fetched when fewer
than 3 valid listings were found in page 1).

| Schedule                | Calls per day (78 models) |
|-------------------------|---------------------------|
| Every 3 hours (default) | ~400-800                  |
| Hourly                  | ~1,500-3,000              |
| 4x daily                | ~200-400                  |

All well below the 5,000/day free allocation.
