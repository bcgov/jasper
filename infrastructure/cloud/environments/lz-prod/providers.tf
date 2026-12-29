terraform {
  required_version = "~> 1.16.4"
  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.75.0"
    }

    tls = {
      source  = "hashicorp/tls"
      version = "4.4.2"
    }
  }

  backend "s3" {
    encrypt      = true
    use_lockfile = true
  }
}

provider "aws" {
  region = var.region
}
