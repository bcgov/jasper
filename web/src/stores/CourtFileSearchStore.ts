import { KeyValueInfo } from '@/types/common';
import { CourtFileSearchCriteria, FileDetail } from '@/types/courtFileSearch';
import { isProhibitedCourtLevel } from '@/utils/courtFileAccess';
import { defineStore } from 'pinia';

export const useCourtFileSearchStore = defineStore('CourtFileSearchStore', {
  persist: true,
  state: () => ({
    filesForViewing: [] as KeyValueInfo[],
    searchCriteria: {} as CourtFileSearchCriteria,
    searchResults: [] as FileDetail[],
  }),
  getters: {
    selectedFiles: (state) => {
      const idSelector = state.searchCriteria.isCriminal
        ? 'mdocJustinNo'
        : 'physicalFileId';
      return state.filesForViewing.filter((file) => {
        if (!file.key) return true;
        const matches = state.searchResults.filter(
          (result) => result[idSelector] === String(file.key)
        );
        return (
          !matches.length ||
          matches.some((result) => !isProhibitedCourtLevel(result.courtLevelCd))
        );
      });
    },
    currentSearchCriteria: (state) => state.searchCriteria,
    currentSearchResults: (state) => state.searchResults,
  },
  actions: {
    addFilesForViewing({ searchCriteria, searchResults, files }): void {
      this.searchCriteria = searchCriteria;
      this.searchResults = [...searchResults];
      this.filesForViewing = [...files];
    },
    clearSelectedFiles(): void {
      this.filesForViewing.length = 0;
      this.searchCriteria = {} as CourtFileSearchCriteria;
      this.searchResults = [];
    },
    removeCurrentViewedFileId(fileId: string): void {
      this.filesForViewing = this.filesForViewing.filter(
        (c) => c.key !== fileId
      );
    },
  },
});
