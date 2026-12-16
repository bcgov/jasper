import { ArtifactService } from '@/services/ArtifactService';
import { IHttpService } from '@/services/HttpService';
import {
  ArtifactType,
  NoteArtifact,
  SearchArtifactsCriteria,
} from '@/types/UserArtifact';
import { beforeEach, describe, expect, it, Mock, vi } from 'vitest';

const mockHttpService = {
  get: vi.fn(),
  post: vi.fn(),
  put: vi.fn(),
  delete: vi.fn(),
} as unknown as IHttpService;

class TestableArtifactService extends ArtifactService {
  constructor() {
    super(mockHttpService);
  }
}

describe('ArtifactService', () => {
  let service: ArtifactService;

  beforeEach(() => {
    vi.clearAllMocks();
    service = new TestableArtifactService();
  });

  describe('updateArtifact', () => {
    it('encodes the supplied ID in the URL and uses it in the request body', async () => {
      const artifact: NoteArtifact = {
        id: 'different-id',
        artifactType: ArtifactType.NOTE,
        labels: { physicalFileId: '123' },
        content: 'updated note',
        tags: ['important'],
      };
      const id = 'file/with spaces?';
      (mockHttpService.put as Mock).mockResolvedValueOnce(artifact);

      await service.updateArtifact(id, artifact);

      expect(mockHttpService.put).toHaveBeenCalledTimes(1);
      expect(mockHttpService.put).toHaveBeenCalledWith(
        'api/artifacts/file%2Fwith%20spaces%3F',
        {
          id: 'file/with spaces?',
          artifactType: ArtifactType.NOTE,
          labels: { physicalFileId: '123' },
          content: 'updated note',
          tags: ['important'],
        }
      );
    });

    describe('upsertArtifact', () => {
      it('puts the artifact at the collection endpoint', async () => {
        const artifact: NoteArtifact = {
          artifactType: ArtifactType.NOTE,
          labels: { physicalFileId: '123' },
          content: 'new note',
          tags: [],
        };
        (mockHttpService.put as Mock).mockResolvedValueOnce(artifact);

        await service.upsertArtifact(artifact);

        expect(mockHttpService.put).toHaveBeenCalledWith(
          'api/artifacts',
          artifact
        );
      });
    });
  });

  describe('searchArtifacts', () => {
    const criteria: SearchArtifactsCriteria = {
      artifactType: ArtifactType.NOTE,
      labelMatches: { physicalFileId: '123' },
    };

    const mockNote: NoteArtifact = {
      id: '507f1f77bcf86cd799439011',
      artifactType: ArtifactType.NOTE,
      labels: { physicalFileId: '123' },
      content: 'note',
      tags: [],
    };

    it('should post the criteria to the search endpoint', async () => {
      (mockHttpService.post as Mock).mockResolvedValueOnce([]);

      await service.searchArtifacts(criteria);

      expect(mockHttpService.post).toHaveBeenCalledTimes(1);
      expect(mockHttpService.post).toHaveBeenCalledWith(
        'api/artifacts/search',
        criteria
      );
    });

    it('should pass optional filters through unchanged', async () => {
      (mockHttpService.post as Mock).mockResolvedValueOnce([]);
      const fullCriteria: SearchArtifactsCriteria = {
        ...criteria,
        tags: ['a', 'b'],
        createdAfter: '2026-01-01T00:00:00Z',
        createdBefore: '2026-02-01T00:00:00Z',
        updatedAfter: '2026-03-01T00:00:00Z',
        updatedBefore: '2026-04-01T00:00:00Z',
        includeDeleted: true,
        documentKey: 'civil-document:file-1:document-1',
      };

      await service.searchArtifacts(fullCriteria);

      expect(mockHttpService.post).toHaveBeenCalledWith(
        'api/artifacts/search',
        fullCriteria
      );
    });

    it('should return the artifacts from the response', async () => {
      (mockHttpService.post as Mock).mockResolvedValueOnce([mockNote]);

      const result = await service.searchArtifacts(criteria);

      expect(result).toEqual([mockNote]);
    });

    it('should return an empty list when nothing matches', async () => {
      (mockHttpService.post as Mock).mockResolvedValueOnce([]);

      const result = await service.searchArtifacts(criteria);

      expect(result).toEqual([]);
    });

    it('should propagate API errors', async () => {
      (mockHttpService.post as Mock).mockRejectedValueOnce(
        new Error('Request failed with status code 400')
      );

      await expect(service.searchArtifacts(criteria)).rejects.toThrow(
        'Request failed with status code 400'
      );
    });
  });
});
