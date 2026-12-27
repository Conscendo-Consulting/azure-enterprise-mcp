variable "audience" {
  description = "Client ID of the single-tenant API registration (v2 tokens)."
  type        = string
  validation {
    condition     = can(regex("^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$", var.audience))
    error_message = "Supply an application GUID."
  }
}

variable "image" {
  description = "Public image built from src, pinned to its digest."
  type        = string
  validation {
    condition     = can(regex("^.+@sha256:[0-9a-f]{64}$", var.image))
    error_message = "Use a digest rather than a mutable tag."
  }
}

# Keeps the audit trail of proposals, approvals, issues and refusals.
resource "azurerm_log_analytics_workspace" "demo" {
  name                = "${var.name}-logs"
  location            = azurerm_resource_group.demo.location
  resource_group_name = azurerm_resource_group.demo.name
  sku                 = "PerGB2018"
  retention_in_days   = 30
  daily_quota_gb      = 1 # Ingestion can exceed the quota before collection pauses until reset.
}

resource "azurerm_container_app_environment" "demo" {
  name                       = "${var.name}-env"
  location                   = azurerm_resource_group.demo.location
  resource_group_name        = azurerm_resource_group.demo.name
  logs_destination           = "log-analytics"
  log_analytics_workspace_id = azurerm_log_analytics_workspace.demo.id
}

resource "azurerm_container_app" "credits" {
  name                         = "${var.name}-credits"
  resource_group_name          = azurerm_resource_group.demo.name
  container_app_environment_id = azurerm_container_app_environment.demo.id
  revision_mode                = "Single"

  template {
    min_replicas = 1
    max_replicas = 1
    container {
      name   = "credits"
      image  = var.image
      cpu    = 0.25
      memory = "0.5Gi"
      env {
        name  = "TenantId"
        value = data.azurerm_client_config.current.tenant_id
      }
      env {
        name  = "Audience"
        value = var.audience
      }
    }
  }
  ingress {
    external_enabled           = true
    allow_insecure_connections = false
    target_port                = 8080
    traffic_weight {
      percentage      = 100
      latest_revision = true
    }
  }
}

output "mcp_url" {
  value = "https://${azurerm_container_app.credits.ingress[0].fqdn}/mcp"
}
