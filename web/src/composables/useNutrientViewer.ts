import type NutrientViewer from '@nutrient-sdk/viewer';
import type {
  Instance,
  InstantJSON,
  StandaloneConfiguration,
} from '@nutrient-sdk/viewer';
import { ref } from 'vue';

type NutrientViewerApi = typeof NutrientViewer;
type ViewerConfiguration = Omit<
  StandaloneConfiguration,
  'container' | 'document'
>;
type ViewerDisposer = () => void | Promise<void>;

interface UseNutrientViewerOptions {
  nutrientViewer: NutrientViewerApi;
  configuration: ViewerConfiguration;
}

export function useNutrientViewer({
  nutrientViewer,
  configuration,
}: UseNutrientViewerOptions) {
  const viewerContainer = ref<HTMLElement | null>(null);
  const disposers = new Set<ViewerDisposer>();
  let instance: Instance | undefined;
  let pendingLoad: Promise<Instance> | undefined;
  let pendingLoadCompletion: Promise<Instance | undefined> | undefined;
  let disposePromise: Promise<void> | undefined;
  let disposed = false;

  function getInstance(): Instance | undefined {
    return instance;
  }

  function requireInstance(): Instance {
    if (!instance) {
      throw new Error('The PDF viewer is not loaded.');
    }

    return instance;
  }

  function registerDisposer(disposer: ViewerDisposer): () => void {
    if (disposed) {
      throw new Error(
        'Cannot register a disposer after the viewer is disposed.'
      );
    }

    disposers.add(disposer);
    return () => disposers.delete(disposer);
  }

  async function loadViewer(
    document: string,
    instantJSON?: InstantJSON
  ): Promise<Instance | undefined> {
    if (disposed) {
      throw new Error('Cannot load a disposed PDF viewer.');
    }
    if (instance || pendingLoad) {
      throw new Error('The PDF viewer is already loading or loaded.');
    }

    const container = viewerContainer.value;
    if (!container) {
      throw new Error('The PDF viewer container is not mounted.');
    }

    const loadConfiguration: StandaloneConfiguration = {
      ...configuration,
      container,
      document,
      ...(instantJSON ? { instantJSON } : {}),
    };

    void nutrientViewer.preloadWorker(loadConfiguration).catch((error) => {
      console.warn('Nutrient worker preload failed:', error);
    });

    const currentLoad = nutrientViewer.load(loadConfiguration);
    pendingLoad = currentLoad;
    const currentLoadCompletion = (async () => {
      const loadedInstance = await currentLoad;

      if (disposed) {
        nutrientViewer.unload(loadedInstance);
        return undefined;
      }

      instance = loadedInstance;
      return loadedInstance;
    })();
    pendingLoadCompletion = currentLoadCompletion;

    try {
      return await currentLoadCompletion;
    } finally {
      if (pendingLoad === currentLoad) {
        pendingLoad = undefined;
      }
      if (pendingLoadCompletion === currentLoadCompletion) {
        pendingLoadCompletion = undefined;
      }
    }
  }

  async function dispose(): Promise<void> {
    if (disposePromise) {
      return disposePromise;
    }

    disposed = true;
    const loadedInstance = instance;
    const loadCompletion = pendingLoadCompletion;
    instance = undefined;
    const registeredDisposers = [...disposers];
    disposers.clear();

    disposePromise = (async () => {
      const errors: unknown[] = [];
      const disposalResults = await Promise.allSettled(
        registeredDisposers.map((disposer) => Promise.resolve().then(disposer))
      );

      disposalResults.forEach((result) => {
        if (result.status === 'rejected') {
          errors.push(result.reason);
        }
      });

      if (loadedInstance) {
        try {
          nutrientViewer.unload(loadedInstance);
        } catch (error) {
          errors.push(error);
        }
      }

      if (loadCompletion) {
        try {
          await loadCompletion;
        } catch (error) {
          errors.push(error);
        }
      }

      if (errors.length > 0) {
        throw new AggregateError(errors, 'Failed to dispose the PDF viewer.');
      }
    })();

    return disposePromise;
  }

  return {
    dispose,
    getInstance,
    loadViewer,
    registerDisposer,
    requireInstance,
    viewerContainer,
  };
}
