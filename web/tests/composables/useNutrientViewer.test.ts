import { useNutrientViewer } from '@/composables/useNutrientViewer';
import type NutrientViewer from '@nutrient-sdk/viewer';
import type { Instance } from '@nutrient-sdk/viewer';
import { beforeEach, describe, expect, it, vi } from 'vitest';

describe('useNutrientViewer', () => {
  const instance = {} as Instance;
  const load = vi.fn();
  const preloadWorker = vi.fn();
  const unload = vi.fn();
  const nutrientViewer = {
    load,
    preloadWorker,
    unload,
  } as unknown as typeof NutrientViewer;

  const createSubject = () =>
    useNutrientViewer({
      nutrientViewer,
      configuration: {
        licenseKey: 'license-key',
        useCDN: true,
      },
    });

  beforeEach(() => {
    load.mockReset();
    load.mockResolvedValue(instance);
    preloadWorker.mockReset();
    preloadWorker.mockResolvedValue(undefined);
    unload.mockReset();
    unload.mockResolvedValue(undefined);
  });

  it('loads the viewer into the mounted container element', async () => {
    const subject = createSubject();
    const container = document.createElement('div');
    subject.viewerContainer.value = container;

    await expect(subject.loadViewer('document-data')).resolves.toBe(instance);

    expect(load).toHaveBeenCalledWith({
      container,
      document: 'document-data',
      licenseKey: 'license-key',
      useCDN: true,
    });
    expect(subject.getInstance()).toBe(instance);
    expect(subject.requireInstance()).toBe(instance);
  });

  it('loads saved Instant JSON with the document', async () => {
    const subject = createSubject();
    const container = document.createElement('div');
    const instantJSON = {
      format: 'https://pspdfkit.com/instant-json/v1' as const,
      annotations: [],
    };
    subject.viewerContainer.value = container;

    await subject.loadViewer('document-data', instantJSON);

    expect(load).toHaveBeenCalledWith({
      container,
      document: 'document-data',
      instantJSON,
      licenseKey: 'license-key',
      useCDN: true,
    });
  });

  it('rejects loading before the container is mounted', async () => {
    const subject = createSubject();

    await expect(subject.loadViewer('document-data')).rejects.toThrow(
      'The PDF viewer container is not mounted.'
    );
    expect(load).not.toHaveBeenCalled();
  });

  it('runs registered disposers before unloading and disposes once', async () => {
    const subject = createSubject();
    const container = document.createElement('div');
    const callOrder: string[] = [];
    subject.viewerContainer.value = container;
    subject.registerDisposer(async () => {
      callOrder.push('dispose');
    });
    unload.mockImplementation(async () => {
      callOrder.push('unload');
    });
    await subject.loadViewer('document-data');

    await subject.dispose();
    await subject.dispose();

    expect(callOrder).toEqual(['dispose', 'unload']);
    expect(unload).toHaveBeenCalledTimes(1);
    expect(subject.getInstance()).toBeUndefined();
  });

  it('unloads an instance that resolves after disposal', async () => {
    let resolveLoad!: (loadedInstance: Instance) => void;
    load.mockReturnValue(
      new Promise<Instance>((resolve) => {
        resolveLoad = resolve;
      })
    );
    const subject = createSubject();
    subject.viewerContainer.value = document.createElement('div');

    const loadPromise = subject.loadViewer('document-data');
    const disposePromise = subject.dispose();
    resolveLoad(instance);

    await disposePromise;
    await expect(loadPromise).resolves.toBeUndefined();
    expect(unload).toHaveBeenCalledWith(instance);
    expect(subject.getInstance()).toBeUndefined();
  });

  it('unloads the viewer and surfaces disposer failures', async () => {
    const failure = new Error('pending annotation save failed');
    const subject = createSubject();
    subject.viewerContainer.value = document.createElement('div');
    subject.registerDisposer(() => {
      throw failure;
    });
    await subject.loadViewer('document-data');

    await expect(subject.dispose()).rejects.toEqual(
      new AggregateError([failure], 'Failed to dispose the PDF viewer.')
    );
    expect(unload).toHaveBeenCalledWith(instance);
  });
});
