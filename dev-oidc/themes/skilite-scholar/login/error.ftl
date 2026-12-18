<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="We couldn't complete sign-in"
    subtitle="Your local Starter plan and research workspaces remain safely available on your computer."
    stepLabel="Authentication Notice"
    showDevNotice=(realm?? && realm.name?lower_case?contains("dev"))>

  <p class="sk-hint" style="margin-bottom:18px">
    Please close this tab, return to Skilite Scholar Desktop, and start the sign-in process again.
  </p>

  <#if client?? && client.baseUrl?has_content>
    <a class="sk-btn sk-btn-primary" href="${client.baseUrl}">Return to Application</a>
  </#if>
</@layout.skiliteLayout>
