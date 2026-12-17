# PayPal Sandbox checkout

The approved enquiry and quotation flow remains unchanged. PayPal is used only after an admin-approved order is available for payment.

## Configure local API credentials

1. In the PayPal Developer Dashboard, create a Sandbox REST app under a Sandbox Business account. Copy its Client ID and Secret, and create a separate Sandbox Personal account to act as the test buyer.
2. Put these settings in `src/RashePharma.Api/.env` (do not commit real credentials):

   ```dotenv
   PayPal__Environment=Sandbox
   PayPal__ClientId=YOUR_SANDBOX_CLIENT_ID
   PayPal__ClientSecret=YOUR_SANDBOX_CLIENT_SECRET
   Frontend__BaseUrl=http://localhost:3000
   ```

3. Apply the payment schema migration from the repository root:

   ```powershell
   dotnet ef database update --project src/RashePharma.Infrastructure/RashePharma.Infrastructure.csproj --startup-project src/RashePharma.Api/RashePharma.Api.csproj
   ```

4. Run the API and frontend locally. Open an admin-approved unpaid order, choose **Pay with PayPal**, and sign in at the PayPal Sandbox checkout with the Sandbox Personal buyer. The API verifies and captures the approved payment before changing the order to Paid.

The API defaults to the Sandbox endpoint. Do not set `PayPal__Environment=Live` for local testing. Live payments also require live credentials and PayPal approval for the merchant's pharmaceutical business category.
