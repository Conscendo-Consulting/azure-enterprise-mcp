mock_provider "azurerm" {
  override_during = plan
  mock_data "azurerm_client_config" {
    defaults = { tenant_id = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" }
  }
  mock_resource "azurerm_log_analytics_workspace" {
    defaults = { id = "/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/rg/providers/Microsoft.OperationalInsights/workspaces/logs" }
  }
  mock_resource "azurerm_container_app_environment" {
    defaults = { id = "/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/rg/providers/Microsoft.App/managedEnvironments/env" }
  }
}
variables {
  name     = "csdemo1234"
  audience = "33333333-3333-3333-3333-333333333333"
  image    = "registry.example.com/credits@sha256:0000000000000000000000000000000000000000000000000000000000000000"
}
run "single_replica_https" {
  command = plan
  assert {
    condition     = !azurerm_container_app.credits.ingress[0].allow_insecure_connections
    error_message = "Bearer tokens must not travel over HTTP."
  }
  # The order book lives in memory, so a second replica would split approvals.
  assert {
    condition     = azurerm_container_app.credits.template[0].min_replicas == 1 && azurerm_container_app.credits.template[0].max_replicas == 1 && azurerm_container_app.credits.revision_mode == "Single"
    error_message = "Keep exactly one replica while state is in memory."
  }
}
run "keeps_logs" {
  command = plan
  assert {
    condition     = azurerm_container_app_environment.demo.logs_destination == "log-analytics" && azurerm_log_analytics_workspace.demo.retention_in_days >= 30
    error_message = "Keep approval and refusal records for at least 30 days."
  }
}
run "reject_mutable_tag" {
  command = plan
  variables { image = "registry.example.com/credits:latest" }
  expect_failures = [var.image]
}
run "reject_audience" {
  command = plan
  variables { audience = "api://credits" }
  expect_failures = [var.audience]
}
