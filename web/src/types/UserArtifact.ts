export enum ArtifactType {
  NOTE = 'Note',
  ANNOTATION = 'Annotation',
}

interface UserArtifactBase {
  id?: string;
  artifactType: ArtifactType;
  labels: Record<string, string>;
  isDeleted?: boolean;
  deletedDate?: string;
  deletedByUserId?: string;
  createdDate?: string;
  updatedDate?: string;
}

export interface NoteArtifact extends UserArtifactBase {
  artifactType: ArtifactType.NOTE;
  content: string;
  relatedDate?: string;
  tags: string[];
}

export interface AnnotationArtifact extends UserArtifactBase {
  artifactType: ArtifactType.ANNOTATION;
  documentKey: string;
  documentId: string;
  documentHash: string;
  documentSourceDate?: string;
  annotationData: string;
  isStale: boolean;
}

export type UserArtifact = NoteArtifact | AnnotationArtifact;

export interface SearchArtifactsCriteria {
  artifactType: ArtifactType;
  labelMatches: Record<string, string>;
  tags?: string[];
  createdAfter?: string;
  createdBefore?: string;
  updatedAfter?: string;
  updatedBefore?: string;
  includeDeleted?: boolean;
  documentKey?: string;
}
