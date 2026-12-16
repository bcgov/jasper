import { SearchArtifactsCriteria, UserArtifact } from '@/types/UserArtifact';
import { IHttpService } from './HttpService';
import { ServiceBase } from './ServiceBase';

export class ArtifactService extends ServiceBase {
  private readonly baseUrl: string = 'api/artifacts';

  constructor(httpService: IHttpService) {
    super(httpService);
  }

  createArtifact<TArtifact extends UserArtifact>(
    artifact: TArtifact
  ): Promise<TArtifact> {
    return this.httpService.post<TArtifact>(this.baseUrl, artifact);
  }

  getArtifactById(
    id: string,
    includeDeleted: boolean = false
  ): Promise<UserArtifact> {
    return this.httpService.get<UserArtifact>(
      `${this.baseUrl}/${encodeURIComponent(id)}`,
      { includeDeleted }
    );
  }

  updateArtifact<TArtifact extends UserArtifact>(
    id: string,
    artifact: TArtifact
  ): Promise<TArtifact> {
    return this.httpService.put<TArtifact>(
      `${this.baseUrl}/${encodeURIComponent(id)}`,
      { ...artifact, id }
    );
  }

  upsertArtifact<TArtifact extends UserArtifact>(
    artifact: TArtifact
  ): Promise<TArtifact> {
    return this.httpService.put<TArtifact>(this.baseUrl, artifact);
  }

  deleteArtifact(id: string): Promise<void> {
    return this.httpService.delete<void>(
      `${this.baseUrl}/${encodeURIComponent(id)}`
    );
  }

  searchArtifacts(criteria: SearchArtifactsCriteria): Promise<UserArtifact[]> {
    return this.httpService.post<UserArtifact[]>(
      `${this.baseUrl}/search`,
      criteria
    );
  }
}
