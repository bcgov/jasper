import FamilyDeskOrderDetails from '@/components/documents/FamilyDeskOrderDetails.vue';
import ReviewModal from '@/components/documents/ReviewModal.vue';
import RichTextEditor from '@/components/shared/RichTextEditor.vue';
import { PERMISSIONS } from '@/constants/permissions';
import { useCommonStore, useOrdersStore } from '@/stores';
import type { Order, OrderReview } from '@/types';
import { OrderCourtLisTypeEnum, OrderReviewStatus } from '@/types/common';
import type { Editor } from '@tiptap/core';
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { type ComponentPublicInstance, nextTick } from 'vue';

enableAutoUnmount(afterEach);

vi.mock('@/components/documents/DocumentUpload.vue', () => ({
  default: {
    name: 'DocumentUpload',
    props: ['disabled', 'show', 'selectedFile', 'text'],
    emits: ['update:show', 'update:selectedFile'],
    template: '<div data-testid="document-upload">' + '<slot />' + '</div>',
  },
}));

const ORDER_ID = 'order-123';

const createOrder = (courtListType: string, id = ORDER_ID): Order => ({
  id,
  courtListType,
  packageId: 1,
  priorityType: '',
  packageDocumentId: '',
  packageName: '',
  receivedDate: '',
  processedDate: '',
  courtClass: '',
  courtFileNumber: '',
  styleOfCause: '',
  physicalFileId: '',
  status: OrderReviewStatus.Pending,
  packageDocuments: [],
  relevantCeisDocuments: [],
  supportingDocsCount: 0,
});

const familyDeskOrder = createOrder(OrderCourtLisTypeEnum.PFM);
const nonFamilyDeskOrder = createOrder(OrderCourtLisTypeEnum.PCS);

type ReviewOrderMock = ReturnType<typeof vi.fn> &
  ((review: OrderReview) => Promise<void>);

let reviewOrderMock: ReviewOrderMock;

const getReviewCalls = (
  mock: ReviewOrderMock = reviewOrderMock
): OrderReview[][] => mock.mock.calls as OrderReview[][];

describe('ReviewModal.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    reviewOrderMock = vi.fn().mockResolvedValue(undefined) as ReviewOrderMock;
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  const createWrapper = (
    props: { order?: Order; canApprove?: boolean } = {},
    modelValue = true
  ) => {
    return mount(ReviewModal, {
      props: {
        order: nonFamilyDeskOrder,
        canApprove: false,
        modelValue,
        reviewOrder: reviewOrderMock,
        ...props,
      },
    });
  };

  describe('Dialog visibility', () => {
    it('should show dialog when modelValue is true', () => {
      const wrapper = createWrapper({}, true);
      expect(wrapper.find('v-card').exists()).toBe(true);
    });

    it('should emit update:modelValue when close button is clicked', async () => {
      const wrapper = createWrapper();
      const closeButton = wrapper.find('[aria-label="Close dialog"]');
      await closeButton.trigger('click');
      expect(wrapper.emitted('update:modelValue')).toBeTruthy();
      expect(wrapper.emitted('update:modelValue')?.[0]).toEqual([false]);
    });
  });

  describe('Header and UI elements', () => {
    it('should render dialog title for an order', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain('Review Order');
    });

    it('should render dialog title for a desk order application', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.text()).toContain('Review Application');
    });

    it('should render instruction text', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain(
        'Add any notes or reasoning for your decision'
      );
      expect(wrapper.text()).toContain(
        'Required for any action other than Submit'
      );
    });

    it('should render comments textarea', () => {
      const wrapper = createWrapper();
      const textarea = wrapper.find('v-textarea');
      expect(textarea.exists()).toBe(true);
    });
  });

  describe('canApprove prop behavior (non-Family Desk order)', () => {
    it('should show signature warning alert when canApprove is false', () => {
      const wrapper = createWrapper({ canApprove: false });
      expect(wrapper.text()).toContain(
        'Document signature is required before submitting'
      );
    });

    it('should not show warning alert when canApprove is true', () => {
      const wrapper = createWrapper({ canApprove: true });
      expect(wrapper.text()).not.toContain(
        'Document signature is required before submitting'
      );
    });
  });

  describe('Family Desk Order (PFM) behavior', () => {
    it('should render the DocumentUpload component when the user has not signed (canApprove=false)', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.find('[data-testid="document-upload"]').exists()).toBe(
        true
      );
    });

    it('should not render the DocumentUpload component when the user has signed (canApprove=true)', () => {
      const wrapper = createWrapper({ order: familyDeskOrder, canApprove: true });
      expect(wrapper.find('[data-testid="document-upload"]').exists()).toBe(
        false
      );
    });

    it('should show the upload-required warning instead of the signature warning', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.text()).toContain(
        'Document upload is required before submitting the order'
      );
      expect(wrapper.text()).not.toContain(
        'Document signature is required before submitting'
      );
    });

    it('should disable Submit until a supporting document has been selected', async () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      const approveButton = wrapper.find('[color="success"]');
      expect(approveButton.attributes('disabled')).toBe('true');

      const upload = wrapper.findComponent({ name: 'DocumentUpload' });
      const fakeFile = new File(['data'], 'order.pdf', {
        type: 'application/pdf',
      });
      upload.vm.$emit('update:selectedFile', fakeFile);
      await nextTick();

      expect(wrapper.find('[color="success"]').attributes('disabled')).toBe(
        'false'
      );
    });

    it('should emit an OrderMade review with signed=false on Submit for a Family Desk order', async () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      const upload = wrapper.findComponent({ name: 'DocumentUpload' });
      const fakeFile = new File(['data'], 'order.pdf', {
        type: 'application/pdf',
      });
      upload.vm.$emit('update:selectedFile', fakeFile);
      await nextTick();

      const submitButton = wrapper.find('[color="success"]');
      await submitButton.trigger('click');
      await flushPromises();

      const calls = getReviewCalls();
      expect(calls.length).toBeGreaterThan(0);
      const review = calls[0][0];
      expect(review.status).toBe(OrderReviewStatus.OrderMade);
      expect(review.signed).toBe(false);
      expect(review.documentData).toBe('');
      expect(review.supportingDocumentData).not.toBe('');
      expect(review).not.toHaveProperty('deskOrderDetails');
    });
  });

  describe('Structured Family Desk Order reviews', () => {
    const editorPermission = PERMISSIONS.USE_FAMILY_DESK_ORDER_EDITOR;
    const emptyValues = {
      comments: '',
      deskOrderDetails: {
        reasons: '',
        directions: '',
        orderTerms: [],
        isClerkToSign: false,
      },
    };

    beforeEach(() => {
      useCommonStore().$patch({
        userInfo: { permissions: [editorPermission] },
      });
    });

    const mountReview = (canApprove = false, order = familyDeskOrder) => {
      const getOrderTermTemplates = vi.fn().mockResolvedValue([]);
      const wrapper = mount(ReviewModal, {
        attachTo: document.body,
        props: {
          order,
          canApprove,
          modelValue: true,
          reviewOrder: reviewOrderMock,
        },
        global: {
          provide: { orderService: { getOrderTermTemplates } },
          stubs: {
            VDialog: {
              props: ['modelValue'],
              emits: ['update:modelValue'],
              template: '<div v-if="modelValue" role="dialog"><slot /></div>',
            },
            VTextarea: {
              props: ['modelValue', 'label', 'disabled'],
              emits: ['update:modelValue'],
              template:
                '<textarea :aria-label="label" :disabled="disabled" :value="modelValue" ' +
                '@input="$emit(\'update:modelValue\', $event.target.value)" />',
            },
            VCheckbox: {
              props: ['modelValue', 'disabled'],
              emits: ['update:modelValue'],
              template:
                '<input type="checkbox" :checked="modelValue" :disabled="disabled" ' +
                '@change="$emit(\'update:modelValue\', $event.target.checked)" />',
            },
            VMenu: { template: '<slot name="activator" :props="{}" />' },
          },
        },
      });
      const form = () => wrapper.getComponent(FamilyDeskOrderDetails);
      const clerk = () =>
        wrapper.get<HTMLInputElement>('input[type="checkbox"]');
      const editor = (label: string) => {
        const field = form()
          .findAllComponents(RichTextEditor)
          .find((field) => field.props('label') === label);
        if (!field) throw new Error(`Missing ${label} editor.`);
        return field.get<HTMLElement & { editor: Editor }>('[role="textbox"]');
      };
      const setContent = async (label: string, html: string) => {
        editor(label).element.editor.commands.setContent(html);
        await nextTick();
      };
      const addTerm = async () => {
        await form().get('[aria-label="Add term"]').trigger('click');
        await flushPromises();
      };
      const submit = () => wrapper.get('[color="success"]').trigger('click');
      const closeButton = () => wrapper.get('[aria-label="Close dialog"]');
      const discardDialogSelector = '[role="dialog"][aria-labelledby]';
      const discardDialog = () => wrapper.find(discardDialogSelector);
      const discardAction = (label: 'Continue Editing' | 'Discard Changes') => {
        const action = discardDialog()
          .findAll('v-btn')
          .find((button) => button.text() === label);
        if (!action) throw new Error(`Missing ${label} action.`);
        return action;
      };
      const dismissDiscard = () =>
        wrapper
          .getComponent<ComponentPublicInstance>(discardDialogSelector)
          .vm.$emit('update:modelValue', false);
      return {
        wrapper,
        form,
        clerk,
        editor,
        setContent,
        addTerm,
        submit,
        closeButton,
        discardDialog,
        discardAction,
        dismissDiscard,
        getOrderTermTemplates,
      };
    };

    it.each([
      { type: 'PFM', signed: false, permitted: true, workflow: 'editor' },
      { type: 'PFM', signed: false, permitted: false, workflow: 'upload' },
      { type: 'PFM', signed: false, permitted: undefined, workflow: 'upload' },
      { type: 'PFM', signed: true, permitted: true, workflow: 'pdf' },
      { type: 'PFM', signed: true, permitted: false, workflow: 'pdf' },
      { type: 'PSM', signed: false, permitted: true, workflow: 'signature' },
      { type: 'PSC', signed: false, permitted: true, workflow: 'signature' },
      { type: 'PFA', signed: false, permitted: true, workflow: 'signature' },
      { type: 'PCS', signed: false, permitted: true, workflow: 'signature' },
    ])(
      'uses $workflow for $type (signed: $signed, permitted: $permitted)',
      ({ type, signed, permitted, workflow }) => {
        const permissions =
          permitted === undefined
            ? undefined
            : permitted
              ? [editorPermission]
              : [];
        useCommonStore().$patch({ userInfo: { permissions } });
        const { wrapper, getOrderTermTemplates } = mountReview(
          signed,
          createOrder(type)
        );
        expect(wrapper.findComponent(FamilyDeskOrderDetails).exists()).toBe(
          workflow === 'editor'
        );
        expect(getOrderTermTemplates).toHaveBeenCalledTimes(
          workflow === 'editor' ? 1 : 0
        );
        expect(wrapper.find('[data-testid="document-upload"]').exists()).toBe(
          workflow === 'upload'
        );
        expect(wrapper.text().includes('Document upload is required')).toBe(
          workflow === 'upload'
        );
        expect(wrapper.text().includes('Document signature is required')).toBe(
          workflow === 'signature'
        );
        expect(
          wrapper.findAll('textarea[aria-label="Comments for Registry"]')
        ).toHaveLength(workflow === 'editor' ? 0 : 1);
      }
    );

    it.each([false, true])(
      'closes the legacy review (signed: %s) without prompting even with comments',
      async (signed) => {
        useCommonStore().$patch({ userInfo: { permissions: [] } });
        const { wrapper, closeButton, discardDialog } = mountReview(signed);
        await wrapper
          .get('textarea[aria-label="Comments for Registry"]')
          .setValue('Legacy comment');

        await closeButton().trigger('click');

        expect(wrapper.emitted('update:modelValue')).toEqual([[false]]);
        expect(discardDialog().exists()).toBe(false);
      }
    );

    it.each([false, true])(
      'closes without prompting when only empty content is present (blank term: %s)',
      async (blankTerm) => {
        const { wrapper, addTerm, closeButton, discardDialog } = mountReview();
        await flushPromises();
        if (blankTerm) await addTerm();

        await closeButton().trigger('click');

        expect(wrapper.emitted('update:modelValue')).toEqual([[false]]);
        expect(discardDialog().exists()).toBe(false);
        expect(wrapper.text()).not.toContain('Enter a term or delete it.');
      }
    );

    it('submits empty optional sections and zero terms and starts the existing countdown', async () => {
      vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
      const { wrapper, submit, closeButton, discardDialog } = mountReview();
      await flushPromises();
      expect(wrapper.text()).toContain('Review Application');
      expect(wrapper.text()).toContain('Reasons');
      expect(wrapper.text()).toContain('Directions');
      expect(wrapper.text()).toContain('Insert a term');
      expect(wrapper.get('[color="success"]').attributes('disabled')).toBe(
        'false'
      );

      await submit();
      await flushPromises();
      expect(reviewOrderMock).toHaveBeenCalledTimes(1);
      expect(getReviewCalls()[0][0]).toStrictEqual({
        ...emptyValues,
        status: OrderReviewStatus.OrderMade,
        signed: false,
        documentData: '',
        supportingDocumentData: '',
      });
      expect(wrapper.findComponent(FamilyDeskOrderDetails).exists()).toBe(false);
      expect(wrapper.text()).toContain('Your review has been submitted.');
      expect(wrapper.text()).toContain('This tab will close in 15 seconds.');
      vi.advanceTimersByTime(1000);
      await nextTick();
      expect(wrapper.text()).toContain('This tab will close in 14 seconds.');
      await closeButton().trigger('click');
      expect(wrapper.emitted('update:modelValue')).toEqual([[false]]);
      expect(discardDialog().exists()).toBe(false);
    });

    it('blocks a blank term, then submits the corrected plain-text details in display order', async () => {
      const { wrapper, clerk, setContent, addTerm, submit } = mountReview();
      await flushPromises();
      await setContent(
        'Comments for Registry',
        '<p><strong>Notify Jos\u00e9.</strong></p><p>Keep a copy.</p>'
      );
      await setContent('Reasons', '<p>Reasons with <em>emphasis</em>.</p>');
      await setContent('Directions', '<p>Provide a copy.</p>');
      await addTerm();
      await setContent('Term 1', '<p>First term.</p>');
      await addTerm();
      await clerk().setValue(true);

      await submit();
      expect(reviewOrderMock).not.toHaveBeenCalled();
      expect(wrapper.text()).toContain('Enter a term or delete it.');
      expect(wrapper.get('[color="success"]').attributes('disabled')).toBe(
        'false'
      );

      await setContent(
        'Term 2',
        '<p>File:</p><ol><li>R\u00e9sum\u00e9.</li><li>Statement.</li></ol>'
      );
      await submit();
      await flushPromises();
      expect(reviewOrderMock).toHaveBeenCalledTimes(1);
      expect(getReviewCalls()[0][0]).toStrictEqual({
        comments: 'Notify Jos\u00e9.\nKeep a copy.',
        status: OrderReviewStatus.OrderMade,
        signed: false,
        documentData: '',
        supportingDocumentData: '',
        deskOrderDetails: {
          reasons: 'Reasons with emphasis.',
          directions: 'Provide a copy.',
          orderTerms: ['First term.', 'File:\n1. R\u00e9sum\u00e9.\n2. Statement.'],
          isClerkToSign: true,
        },
      });
    });

    it.each([
      {
        status: 400,
        data: ['Order term 2 cannot be empty.'],
        message: 'Order term 2 cannot be empty.',
      },
      {
        status: 400,
        data: {
          error: ['Order term 2 contains text that cannot be submitted to CSO.'],
        },
        message: 'Order term 2 contains text that cannot be submitted to CSO.',
      },
      {
        status: 403,
        data: {
          error: ['Insufficient permissions to submit a structured Family Desk Order.'],
        },
        message: 'Insufficient permissions to submit a structured Family Desk Order.',
      },
      {
        status: undefined,
        data: undefined,
        message: 'Unable to submit your review.',
      },
    ])(
      'preserves editable details after a failed submission ($message)',
      async ({ status, data, message }) => {
        reviewOrderMock.mockRejectedValueOnce(
          status === undefined
            ? new Error('Network error')
            : { originalError: { response: { status, data } } }
        );
        const {
          wrapper, form, clerk, editor, setContent, addTerm, submit,
          closeButton, discardDialog, discardAction,
        } = mountReview();
        await flushPromises();
        await setContent('Comments for Registry', '<p><em>Draft comment</em></p>');
        const comments = editor('Comments for Registry');
        await setContent('Reasons', '<p>Draft reasons</p>');
        await setContent('Directions', '<p>Draft directions</p>');
        await addTerm();
        await setContent('Term 1', '<p><strong>First term</strong></p>');
        await addTerm();
        await setContent('Term 2', '<p>Second term</p>');
        await clerk().setValue(true);
        const draft = form().vm.getValues();

        await submit();
        await flushPromises();
        expect(reviewOrderMock).toHaveBeenCalledTimes(1);
        expect(wrapper.text()).toContain('Review Application');
        expect(
          wrapper.get('[data-testid="review-submit-error"]').text()
        ).toContain(message);
        expect(form().props('disabled')).toBe(false);
        expect(form().vm.getValues()).toEqual(draft);
        expect(editor('Comments for Registry').element).toBe(comments.element);
        expect(comments.get('em').text()).toBe('Draft comment');
        expect(editor('Term 1').get('strong').text()).toBe('First term');

        await closeButton().trigger('click');
        expect(discardDialog().exists()).toBe(true);
        await discardAction('Continue Editing').trigger('click');
        expect(wrapper.emitted('update:modelValue')).toBeUndefined();
        expect(
          wrapper.get('[data-testid="review-submit-error"]').text()
        ).toContain(message);

        await setContent('Term 2', '<p>Corrected term</p>');
        await submit();
        await flushPromises();
        expect(reviewOrderMock).toHaveBeenCalledTimes(2);
        expect(getReviewCalls()[1][0].deskOrderDetails?.orderTerms).toEqual([
          'First term',
          'Corrected term',
        ]);
        expect(wrapper.find('[data-testid="review-submit-error"]').exists()).toBe(
          false
        );
      }
    );

    it('disables the form and ignores duplicate clicks while submitting', async () => {
      let finish!: () => void;
      const pending = new Promise<void>((resolve) => {
        finish = resolve;
      });
      reviewOrderMock.mockReturnValueOnce(pending);
      const { wrapper, form, submit, closeButton, discardDialog, setContent } =
        mountReview();
      await flushPromises();
      await setContent('Comments for Registry', '<p>Draft comment.</p>');

      await Promise.all([submit(), submit()]);
      expect(reviewOrderMock).toHaveBeenCalledTimes(1);
      expect(form().props('disabled')).toBe(true);
      expect(wrapper.get('[color="success"]').attributes('disabled')).toBe(
        'true'
      );
      expect(closeButton().attributes('disabled')).toBe('true');
      await closeButton().trigger('click');
      expect(discardDialog().exists()).toBe(false);
      expect(wrapper.emitted('update:modelValue')).toBeUndefined();
      finish();
      await flushPromises();
    });

    it('only closes and resets the complete form after confirming discard', async () => {
      const {
        wrapper, form, editor, clerk, setContent, addTerm, submit,
        closeButton, discardDialog, discardAction, dismissDiscard,
        getOrderTermTemplates,
      } = mountReview();
      await flushPromises();
      await setContent('Comments for Registry', '<p><strong>Draft</strong></p>');
      await setContent('Reasons', '<p>Reasons.</p>');
      await setContent('Directions', '<p>Directions.</p>');
      await clerk().setValue(true);
      await addTerm();
      await setContent('Term 1', '<p><em>First term.</em></p>');
      await addTerm();
      await submit();
      const draft = form().vm.getValues();
      const instance = form().vm.$;
      const term = editor('Term 1').element;
      expect(wrapper.text()).toContain('Enter a term or delete it.');

      await closeButton().trigger('click');
      expect(wrapper.emitted('update:modelValue')).toBeUndefined();
      expect(form().vm.$).toBe(instance);
      const dialog = discardDialog();
      expect(
        dialog.get(`[id="${dialog.attributes('aria-labelledby')}"]`).text()
      ).toBe('Discard Changes?');
      expect(
        dialog
          .get(`[id="${dialog.attributes('aria-describedby')}"]`)
          .text()
          .replace(/\s+/g, ' ')
      ).toBe(
        'Are you sure you want to close this application? All entered comments, reasons, directions and order terms will be lost.'
      );
      await discardAction('Continue Editing').trigger('click');
      expect(discardDialog().exists()).toBe(false);
      expect(form().vm.$).toBe(instance);
      expect(editor('Term 1').element).toBe(term);
      expect(editor('Term 1').get('em').text()).toBe('First term.');
      expect(editor('Comments for Registry').get('strong').text()).toBe('Draft');
      expect(form().vm.getValues()).toEqual(draft);
      expect(wrapper.text()).toContain('Enter a term or delete it.');

      await closeButton().trigger('click');
      dismissDiscard();
      await nextTick();
      expect(discardDialog().exists()).toBe(false);
      expect(wrapper.emitted('update:modelValue')).toBeUndefined();
      expect(form().vm.getValues()).toEqual(draft);

      await closeButton().trigger('click');
      const discard = discardAction('Discard Changes');
      await Promise.all([discard.trigger('click'), discard.trigger('click')]);
      expect(wrapper.emitted('update:modelValue')).toEqual([[false]]);

      await wrapper.setProps({ modelValue: false });
      expect(wrapper.findComponent(FamilyDeskOrderDetails).exists()).toBe(false);
      await wrapper.setProps({ modelValue: true });
      await flushPromises();
      expect(form().vm.getValues()).toEqual(emptyValues);
      expect(discardDialog().exists()).toBe(false);
      expect(wrapper.text()).not.toContain('Enter a term or delete it.');
      expect(getOrderTermTemplates).toHaveBeenCalledTimes(2);
    });

    it('preserves the populated review through dashboard refreshes and submits it unchanged', async () => {
      const ordersStore = useOrdersStore();
      ordersStore.setOrders([{ ...familyDeskOrder }]);
      const {
        wrapper,
        form,
        clerk,
        editor,
        setContent,
        addTerm,
        submit,
        closeButton,
        discardDialog,
        discardAction,
        getOrderTermTemplates,
      } = mountReview();
      await flushPromises();
      await setContent('Comments for Registry', '<p>Draft comment.</p>');
      await setContent('Reasons', '<p>Draft reasons.</p>');
      await setContent('Directions', '<p>Draft directions.</p>');
      await addTerm();
      await setContent('Term 1', '<p>First term.</p>');
      await addTerm();
      await clerk().setValue(true);
      const instance = form().vm.$;
      const draft = form().vm.getValues();
      const content = form().get<HTMLElement>('.rich-text__content').element;
      content.style.height = '180px';

      await submit();
      expect(reviewOrderMock).not.toHaveBeenCalled();
      const refreshedCollections = [
        [],
        [{ ...familyDeskOrder, courtListType: OrderCourtLisTypeEnum.PCS }],
        [createOrder(OrderCourtLisTypeEnum.PFM, 'another-order')],
        [{ ...familyDeskOrder }],
      ];
      for (const orders of refreshedCollections) {
        ordersStore.setOrders(orders);
        await nextTick();

        expect(wrapper.text()).toContain('Review Application');
        expect(wrapper.find('[data-testid="document-upload"]').exists()).toBe(
          false
        );
        expect(form().vm.$).toBe(instance);
        expect(form().vm.getValues()).toEqual(draft);
        expect(form().get<HTMLElement>('.rich-text__content').element).toBe(
          content
        );
        expect(content.style.height).toBe('180px');
        expect(clerk().element.checked).toBe(true);
        expect(editor('Term 1').attributes('aria-describedby')).toBeUndefined();
        const errorId = editor('Term 2').attributes('aria-describedby');
        expect(form().get(`[id="${errorId}"]`).text()).toBe(
          'Enter a term or delete it.'
        );
      }

      await setContent('Term 2', '<p>Second term.</p>');
      reviewOrderMock.mockRejectedValueOnce(new Error('Network error'));
      await submit();
      await flushPromises();
      ordersStore.setOrders([]);
      await nextTick();

      expect(form().vm.$).toBe(instance);
      expect(
        wrapper.get('[data-testid="review-submit-error"]').text()
      ).toContain('Unable to submit your review.');
      await closeButton().trigger('click');
      expect(discardDialog().exists()).toBe(true);
      expect(wrapper.emitted('update:modelValue')).toBeUndefined();
      await discardAction('Continue Editing').trigger('click');
      await submit();
      await flushPromises();

      expect(getOrderTermTemplates).toHaveBeenCalledTimes(1);
      expect(reviewOrderMock).toHaveBeenCalledTimes(2);
      expect(reviewOrderMock).toHaveBeenLastCalledWith({
        comments: 'Draft comment.',
        deskOrderDetails: {
          reasons: 'Draft reasons.',
          directions: 'Draft directions.',
          orderTerms: ['First term.', 'Second term.'],
          isClerkToSign: true,
        },
        status: OrderReviewStatus.OrderMade,
        signed: false,
        documentData: '',
        supportingDocumentData: '',
      });
    });

    it('does not reuse a structured draft when the active order changes', async () => {
      const otherOrder = createOrder(OrderCourtLisTypeEnum.PFM, 'order-456');
      const { wrapper, form, setContent, submit, closeButton, discardDialog } =
        mountReview();
      await flushPromises();
      await setContent('Comments for Registry', '<p>First order only</p>');
      await setContent('Reasons', '<p>First order reasons</p>');
      reviewOrderMock.mockRejectedValueOnce(new Error('Network error'));
      await submit();
      await flushPromises();
      expect(wrapper.find('[data-testid="review-submit-error"]').exists()).toBe(
        true
      );
      await closeButton().trigger('click');
      expect(discardDialog().exists()).toBe(true);

      await wrapper.setProps({ order: otherOrder });
      await flushPromises();
      expect(form().vm.getValues()).toEqual(emptyValues);
      expect(discardDialog().exists()).toBe(false);
      expect(wrapper.find('[data-testid="review-submit-error"]').exists()).toBe(
        false
      );
    });
  });

  describe('Action buttons - Applications', () => {
    it('should render only the Submit button', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.text()).toContain('Submit');
      expect(wrapper.text()).not.toContain('Reject');
      expect(wrapper.text()).not.toContain('Awaiting documentation');
    });

    it('should not render the Reject button for desk orders', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.find('[color="error"]').exists()).toBe(false);
    });

    it('should not render the Awaiting documentation button', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.find('[color="warning"]').exists()).toBe(false);
    });

    it('should not render the required-comments instruction for desk orders', () => {
      const wrapper = createWrapper({ order: familyDeskOrder });
      expect(wrapper.text()).not.toContain(
        'Required for any action other than Submit'
      );
    });
  });

  describe('Action buttons - Orders', () => {
    it('should render two action buttons', () => {
      const wrapper = createWrapper();
      expect(wrapper.text()).toContain('Reject');
      expect(wrapper.text()).not.toContain('Awaiting documentation');
      expect(wrapper.text()).toContain('Submit');
    });

    it('should render Reject button with proper attributes', () => {
      const wrapper = createWrapper();
      const rejectButton = wrapper.find('[color="error"]');
      expect(rejectButton.exists()).toBe(true);
      expect(rejectButton.text()).toContain('Reject');
    });

    it('should not render Awaiting documentation button', () => {
      const wrapper = createWrapper();
      const pendingButton = wrapper.find('[color="warning"]');
      expect(pendingButton.exists()).toBe(false);
    });

    it('should disable Reject when comments are empty', () => {
      const wrapper = createWrapper();
      expect(
        wrapper.find('[color="error"]').attributes('disabled')
      ).toBeDefined();
      expect(wrapper.find('[color="warning"]').exists()).toBe(false);
    });
  });

  describe('Submit functionality', () => {
    it('should render Submit button and be enabled when canApprove is true', () => {
      const wrapper = createWrapper({ canApprove: true });
      const approveButton = wrapper.find('[color="success"]');
      expect(approveButton.exists()).toBe(true);
      expect(approveButton.text()).toContain('Submit');
    });

    it('should render Submit button with proper color and text', () => {
      const wrapper = createWrapper({ canApprove: true });
      const approveButton = wrapper.find('[color="success"]');
      expect(approveButton.exists()).toBe(true);
      expect(approveButton.attributes('color')).toBe('success');
    });

    it('should disable Submit button when canApprove is false', () => {
      const wrapper = createWrapper({ canApprove: false });
      const approveButton = wrapper.find('[color="success"]');
      expect(approveButton.attributes('disabled')).toBeDefined();
    });

    it('should emit a fully-formed review payload with signed=true on Submit for non-Family Desk orders', async () => {
      const wrapper = createWrapper({ canApprove: true });
      const approveButton = wrapper.find('[color="success"]');
      await approveButton.trigger('click');
      await flushPromises();

      const calls = getReviewCalls();
      expect(calls.length).toBeGreaterThan(0);
      const review = calls[0][0];
      expect(review.status).toBe(OrderReviewStatus.Approved);
      expect(review.signed).toBe(true);
      expect(review.documentData).toBe('');
      expect(review.supportingDocumentData).toBe('');
    });

    it('still submits a signed Desk Order when the editor permission is granted', async () => {
      useCommonStore().$patch({
        userInfo: { permissions: [PERMISSIONS.USE_FAMILY_DESK_ORDER_EDITOR] },
      });
      const wrapper = createWrapper({ order: familyDeskOrder, canApprove: true });
      const approveButton = wrapper.find('[color="success"]');
      await approveButton.trigger('click');
      await flushPromises();

      const calls = getReviewCalls();
      expect(calls.length).toBeGreaterThan(0);
      const review = calls[0][0];
      expect(review.status).toBe(OrderReviewStatus.OrderMade);
      expect(review.signed).toBe(true);
      expect(review.documentData).toBe('');
      expect(review.supportingDocumentData).toBe('');
      expect(review).not.toHaveProperty('deskOrderDetails');
    });
  });

  describe('Submit failure', () => {
    beforeEach(() => {
      vi.spyOn(console, 'error').mockImplementation(() => {});
    });

    const submitWithError = async (error: unknown) => {
      reviewOrderMock.mockRejectedValueOnce(error);
      const wrapper = createWrapper({ canApprove: true });
      await wrapper.find('[color="success"]').trigger('click');
      await flushPromises();
      return wrapper;
    };

    it('should show the server error message and stay on the review form', async () => {
      const wrapper = await submitWithError({
        originalError: {
          response: { data: { error: ['Order has already been processed.'] } },
        },
      });

      expect(wrapper.find('[data-testid="review-submit-error"]').text()).toBe(
        'Order has already been processed.'
      );
      expect(wrapper.text()).not.toContain('Review Submitted');
    });

    it('should show the validation messages when the API returns an array', async () => {
      const wrapper = await submitWithError({
        originalError: { response: { data: ['Status is invalid.'] } },
      });

      expect(wrapper.find('[data-testid="review-submit-error"]').text()).toBe(
        'Status is invalid.'
      );
    });

    it('should show a generic message when the error has no server message', async () => {
      const wrapper = await submitWithError(new Error('Network Error'));

      expect(
        wrapper.find('[data-testid="review-submit-error"]').text()
      ).toContain('Unable to submit your review');
    });

    it('should clear the error when the review is submitted again', async () => {
      const wrapper = await submitWithError(new Error('Network Error'));
      expect(wrapper.find('[data-testid="review-submit-error"]').exists()).toBe(
        true
      );

      await wrapper.find('[color="success"]').trigger('click');
      await flushPromises();

      expect(wrapper.find('[data-testid="review-submit-error"]').exists()).toBe(
        false
      );
      expect(wrapper.text()).toContain('Review Submitted');
    });
  });

  describe('Optional file upload', () => {
    const createUploadWrapper = () =>
      mount(ReviewModal, {
        props: {
          order: nonFamilyDeskOrder,
          canApprove: true,
          modelValue: true,
          reviewOrder: reviewOrderMock,
        },
        global: {
          stubs: {
            'v-btn': {
              props: ['disabled'],
              emits: ['click'],
              template:
                '<button :disabled="disabled" @click="$emit(\'click\')"><slot /></button>',
            },
            'v-file-upload': {
              emits: ['update:modelValue'],
              template: '<div data-testid="review-document-upload"></div>',
            },
          },
        },
      });

    it('should emit empty documentData when no file is uploaded', async () => {
      const wrapper = createUploadWrapper();
      const approveButton = wrapper
        .findAll('button')
        .find((button) => button.text().includes('Submit'));

      expect(approveButton).toBeTruthy();
      await approveButton!.trigger('click');
      await flushPromises();

      const calls = getReviewCalls();
      expect(calls.length).toBeGreaterThan(0);
      expect(calls[0]?.[0]?.documentData).toBe('');
      expect(calls[0]?.[0]?.supportingDocumentData).toBe('');
    });
  });

  describe('Submitted confirmation + auto-close', () => {
    it('should swap to the "Review Submitted" view after a successful Approve', async () => {
      const wrapper = createWrapper({ canApprove: true });
      const approveButton = wrapper.find('[color="success"]');
      await approveButton.trigger('click');
      await flushPromises();

      expect(wrapper.text()).toContain('Review Submitted');
      expect(wrapper.text()).toContain('Your review has been submitted.');
      expect(wrapper.text()).toContain('Orders dashboard');
    });

    it('should display the auto-close countdown after submission', async () => {
      vi.useFakeTimers();
      const wrapper = createWrapper({ canApprove: true });

      await wrapper.find('[color="success"]').trigger('click');
      await flushPromises();

      expect(wrapper.text()).toMatch(/This tab will close in 15 seconds\./);
    });

    it('should decrement the countdown each second', async () => {
      vi.useFakeTimers();
      const wrapper = createWrapper({ canApprove: true });

      await wrapper.find('[color="success"]').trigger('click');
      await flushPromises();

      vi.advanceTimersByTime(1000);
      await nextTick();
      expect(wrapper.text()).toMatch(/This tab will close in 14 seconds\./);

      vi.advanceTimersByTime(13_000);
      await nextTick();
      expect(wrapper.text()).toMatch(/This tab will close in 1 second\./);
    });

    it('should call window.close once the countdown reaches zero', async () => {
      vi.useFakeTimers();
      const closeSpy = vi.fn();
      vi.stubGlobal('close', closeSpy);

      const wrapper = createWrapper({ canApprove: true });
      await wrapper.find('[color="success"]').trigger('click');
      await flushPromises();

      vi.advanceTimersByTime(15_000);
      await nextTick();

      expect(closeSpy).toHaveBeenCalledTimes(1);
    });

    it('should reset submitted state and clear comments when the dialog is closed', async () => {
      const wrapper = createWrapper({ canApprove: true });
      await wrapper.find('[color="success"]').trigger('click');
      await flushPromises();
      expect(wrapper.text()).toContain('Review Submitted');

      await wrapper.setProps({ modelValue: false });
      await wrapper.setProps({ modelValue: true });
      await flushPromises();

      expect(wrapper.text()).not.toContain('Review Submitted');
      expect(wrapper.text()).toContain('Review Order');
    });
  });

  describe('Reject submissions', () => {
    const createCommentsWrapper = (canApprove = false) =>
      mount(ReviewModal, {
        props: {
          order: nonFamilyDeskOrder,
          canApprove,
          modelValue: true,
          reviewOrder: reviewOrderMock,
        },
        global: {
          stubs: {
            'v-textarea': {
              props: ['modelValue'],
              emits: ['update:modelValue'],
              template:
                '<textarea :value="modelValue" ' +
                '@input="$emit(\'update:modelValue\', $event.target.value)" />',
            },
          },
        },
      });

    const writeComment = async (
      wrapper: ReturnType<typeof createCommentsWrapper>,
      text: string
    ) => {
      const textarea = wrapper.find('textarea');
      await textarea.setValue(text);
    };

    it('should emit a Rejected review when the Reject button is clicked', async () => {
      const wrapper = createCommentsWrapper();
      await writeComment(wrapper, 'Needs work');

      const rejectButton = wrapper.find('[color="error"]');
      expect(rejectButton.attributes('disabled')).toBe('false');
      await rejectButton.trigger('click');
      await flushPromises();

      const calls = getReviewCalls();
      expect(calls.length).toBeGreaterThan(0);
      expect(calls[0][0].status).toBe(OrderReviewStatus.Unapproved);
      expect(calls[0][0].signed).toBe(false);
      expect(calls[0][0].comments).toBe('Needs work');
    });
  });
});
