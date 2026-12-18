import { Logger } from "@aws-lambda-powertools/logger";
import {
  APIGatewayAuthorizerResult,
  APIGatewayRequestAuthorizerEvent,
  Context,
  PolicyDocument,
  StatementEffect,
} from "aws-lambda";
import SecretsManagerService from "../../../services/secretsManagerService";
import { replaceWithWildcard } from "../../../util";

const X_ORIGIN_VERIFY_HEADER = "x-origin-verify";

export const handler = async (
  event: APIGatewayRequestAuthorizerEvent,
  context: Context
): Promise<APIGatewayAuthorizerResult> => {
  const logger = new Logger({
    serviceName: "auth.authorizer",
  });
  const requestId = context.awsRequestId;

  logger.info("Authorizer request received", { requestId });

  try {
    if (!event.headers || !(X_ORIGIN_VERIFY_HEADER in event.headers)) {
      throw new Error("Error: invalid token");
    }

    // Extract the token from the request
    const verifyToken = event.headers[X_ORIGIN_VERIFY_HEADER];
    const smService = new SecretsManagerService();
    const secretStringJson = await smService.getSecret(
      process.env.VERIFY_SECRET_NAME!
    );

    if (!secretStringJson) {
      throw new Error("Error: invalid token");
    }
    const verifyTokenfromSecretManager = JSON.parse(secretStringJson).verifyKey;

    if (verifyToken !== verifyTokenfromSecretManager) {
      throw new Error("Error: invalid token");
    }

    const policy = generatePolicy("Allow", event.methodArn);
    logger.info("Authorizer outcome", {
      requestId,
      outcome: "authorized",
    });

    return policy;
  } catch {
    logger.warn("Authorizer outcome", {
      requestId,
      outcome: "unauthorized",
    });

    throw new Error("Unauthorized");
  }
};

const generatePolicy = (
  effect: StatementEffect,
  resource: string
): APIGatewayAuthorizerResult => {
  const policyDocument: PolicyDocument = {
    Version: "2012-10-17",
    Statement: [
      {
        Action: "execute-api:Invoke",
        Effect: effect,
        Resource: replaceWithWildcard(resource),
      },
    ],
  };

  const authResponse: APIGatewayAuthorizerResult = {
    principalId: "user",
    context: {
      correlation_id: "generic",
    },
    policyDocument,
  };

  return authResponse;
};
