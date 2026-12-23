export enum AnnotationDocumentKind {
  CRIMINAL_DOCUMENT = 'criminal-document',
  CIVIL_DOCUMENT = 'civil-document',
  ORDER_REFERRED_DOCUMENT = 'order-referred-document',
}

export interface AnnotationDocumentContext {
  documentKey: string;
  sourceDocumentId: string;
  documentHash: string;
  documentSourceDate?: string;
  // Stamped on annotations created or modified in this viewer session.
  appearanceId?: string;
  labels: Record<string, string>;
}

export interface PDFAnnotationContext {
  documents: AnnotationDocumentContext[];
}

export function buildAnnotationDocumentKey({
  kind,
  scopeId,
  sourceDocumentId,
}: {
  kind: AnnotationDocumentKind;
  scopeId: string;
  sourceDocumentId: string;
}): string {
  return [kind, scopeId, sourceDocumentId].map(encodeURIComponent).join(':');
}

export async function createPdfDocumentHash(
  base64Pdf: string
): Promise<string> {
  const normalizedBase64 = base64Pdf.includes(',')
    ? base64Pdf.slice(base64Pdf.indexOf(',') + 1)
    : base64Pdf;
  const bytes =
    typeof Uint8Array.fromBase64 === 'function'
      ? Uint8Array.fromBase64(normalizedBase64)
      : Uint8Array.from(atob(normalizedBase64), (character) =>
          character.charCodeAt(0)
        );
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  const hex =
    typeof digest.toHex === 'function'
      ? digest.toHex()
      : Array.from(digest, (byte) => byte.toString(16).padStart(2, '0')).join(
          ''
        );

  return `sha256:${hex}`;
}
