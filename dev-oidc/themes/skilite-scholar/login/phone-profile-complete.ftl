<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Optional Profile Details"
    subtitle="Add your name or email if you wish. You can skip this step and update details later."
    stepLabel="Profile Completion"
    showDevNotice=(isDevRealm!false)>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="skiliteAction" value="save_profile" />

    <div class="sk-field">
      <label class="sk-label" for="firstName">First name (optional)</label>
      <input id="firstName" name="firstName" type="text" class="sk-input" value="${firstName!''}" autocomplete="given-name" />
    </div>

    <div class="sk-field">
      <label class="sk-label" for="lastName">Last name (optional)</label>
      <input id="lastName" name="lastName" type="text" class="sk-input" value="${lastName!''}" autocomplete="family-name" />
    </div>

    <div class="sk-field">
      <label class="sk-label" for="email">Email address (optional)</label>
      <input id="email" name="email" type="email" class="sk-input" value="${email!''}" autocomplete="email" placeholder="researcher@university.edu" />
      <div class="sk-hint">Used for account notifications if provided. Billing email for Paystack receipts can also be entered during checkout.</div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Saving & returning to Desktop…">
        Save &amp; Continue to Desktop
      </button>
    </div>
  </form>

  <form action="${url.loginAction}" method="post" style="margin-top:10px">
    <input type="hidden" name="skiliteAction" value="skip_profile" />
    <button type="submit" class="sk-btn sk-btn-secondary">Skip for now</button>
  </form>
</@layout.skiliteLayout>
