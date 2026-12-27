<script setup lang="ts">
import OfflineSpecs from '@/components/OfflineSpecs.vue'
import { computed, ref } from 'vue'
import { Deferred, Head, Link, useForm } from '@inertiajs/vue3'
import { MessageSquarePlus, Star } from '@lucide/vue'
import BuyBox from '@/components/BuyBox.vue'
import ProductArt from '@/components/ProductArt.vue'
import ProductCard from '@/components/ProductCard.vue'
import Rail from '@/components/Rail.vue'
import RatingStars from '@/components/RatingStars.vue'
import ReviewCard from '@/components/ReviewCard.vue'
import SpecTable from '@/components/SpecTable.vue'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Skeleton } from '@/components/ui/skeleton'
import { Textarea } from '@/components/ui/textarea'
import { useViewBeacon } from '@/composables/useViewBeacon'
import type { ProductCard as ProductCardData, ProductDetail as ProductDetailData, ReviewItem } from '@/types'

const props = defineProps<{
  product: ProductDetailData
  reviews?: ReviewItem[]
  related?: ProductCardData[]
  canReview?: boolean
}>()

useViewBeacon(() => props.product.id)

// Gallery: the cover first; thumbnails switch the large photo.
const photos = computed(() => (props.product.images.length ? props.product.images : props.product.imageUrl ? [props.product.imageUrl] : []))
const photo = ref(0)

// ---------------------------------------------------------------- review form
const reviewOpen = ref(false)
const reviewForm = useForm({ productId: props.product.id, rating: 5, title: '', body: '' })
const submitReview = () =>
  reviewForm.post('/account/reviews', {
    preserveScroll: true,
    onSuccess: () => {
      reviewOpen.value = false
      reviewForm.reset('title', 'body')
    },
  })
</script>

<template>
  <Head :title="product.name" />

  <div class="mx-auto max-w-7xl px-4 py-6 pb-24 sm:px-6 lg:px-8 lg:pb-6">
    <nav class="text-muted-foreground flex flex-wrap items-center gap-1.5 text-sm" aria-label="Breadcrumb">
      <Link href="/products" prefetch class="hover:text-foreground -my-3 py-3">Products</Link>
      <span aria-hidden="true">/</span>
      <Link :href="`/products?category=${product.categorySlug}`" prefetch class="hover:text-foreground -my-3 py-3">{{
        product.categoryName
      }}</Link>
    </nav>

    <div class="mt-5 grid gap-x-12 gap-y-10 lg:grid-cols-[minmax(0,1fr)_25rem]">
      <div class="lg:col-start-1">
        <div class="bg-card overflow-hidden rounded-xl">
          <Transition
            mode="out-in"
            enter-active-class="transition duration-200"
            enter-from-class="opacity-0"
            leave-active-class="transition duration-100"
            leave-to-class="opacity-0"
          >
            <ProductArt
              :key="photo"
              :seed="product.slug"
              :icon="product.icon"
              :brand="product.brand"
              :image-url="photos[photo] ?? null"
              :alt="product.name"
              rounded="rounded-none"
              class="aspect-square object-contain sm:aspect-[4/3]"
            />
          </Transition>
        </div>
        <div v-if="photos.length > 1" class="mt-3 flex gap-2 overflow-x-auto" role="group" aria-label="Product photos">
          <button
            v-for="(src, i) in photos"
            :key="src"
            type="button"
            :aria-pressed="i === photo"
            :aria-label="`Show photo ${i + 1}`"
            class="size-16 shrink-0 overflow-hidden rounded-lg border-2 transition-all sm:size-20"
            :class="i === photo ? 'border-primary' : 'border-transparent opacity-70 hover:opacity-100'"
            @click="photo = i"
          >
            <img :src="src" alt="" class="size-full object-cover" loading="lazy" />
          </button>
        </div>
        <OfflineSpecs :key="product.id" :id="product.id" :title="product.name" />
      </div>

      <aside class="lg:col-start-2 lg:row-span-2 lg:row-start-1">
        <div class="lg:sticky lg:top-24"><BuyBox :key="product.id" :product="product" /></div>
      </aside>

      <div class="min-w-0 space-y-12 lg:col-start-1">
        <section v-if="product.description || product.summary" aria-labelledby="about-h">
          <h2 id="about-h" class="text-xl font-semibold">About this device</h2>
          <p class="text-muted-foreground mt-3 max-w-[48ch] leading-7 whitespace-pre-line">{{ product.description || product.summary }}</p>
        </section>

        <section v-if="product.specs.length" aria-labelledby="specs-h">
          <h2 id="specs-h" class="text-xl font-semibold">Specifications</h2>
          <SpecTable :specs="product.specs" class="mt-3" />
        </section>

        <section aria-labelledby="reviews-h">
          <div class="flex flex-wrap items-center justify-between gap-3">
            <h2 id="reviews-h" class="text-xl font-semibold">Reviews</h2>
            <Button v-if="canReview" variant="outline" size="sm" @click="reviewOpen = true"><MessageSquarePlus /> Write a review</Button>
          </div>
          <div v-if="product.ratingCount > 0" class="mt-4 flex items-center gap-4">
            <span class="price text-5xl font-semibold tracking-tight">{{ product.ratingAvg.toFixed(1) }}</span>
            <div class="space-y-1">
              <RatingStars :rating="product.ratingAvg" />
              <p class="text-muted-foreground text-sm">
                {{ product.ratingCount.toLocaleString() }} verified {{ product.ratingCount === 1 ? 'review' : 'reviews' }}
              </p>
            </div>
          </div>
          <Deferred data="reviews">
            <template #fallback>
              <div class="mt-5 grid gap-3 sm:grid-cols-2" aria-busy="true">
                <Skeleton v-for="i in 2" :key="i" class="h-32 rounded-xl" />
              </div>
            </template>
            <div v-if="reviews?.length" class="mt-5 grid gap-3 sm:grid-cols-2">
              <ReviewCard v-for="review in reviews" :key="review.id" :review="review" />
            </div>
            <p v-else class="text-muted-foreground mt-4 text-sm">No reviews yet. Only customers who received this product can review it.</p>
          </Deferred>
        </section>
      </div>
    </div>

    <Deferred data="related">
      <template #fallback>
        <div class="mt-16 flex gap-4 overflow-hidden">
          <Skeleton v-for="i in 4" :key="i" class="aspect-[4/5] w-56 shrink-0 rounded-xl" />
        </div>
      </template>
      <Rail v-if="related?.length" title="You might also like" class="!px-0">
        <ProductCard v-for="p in related" :key="p.id" :product="p" class="w-56 shrink-0 snap-start sm:w-60" />
      </Rail>
    </Deferred>
  </div>

  <Dialog v-model:open="reviewOpen">
    <DialogContent class="sm:max-w-md">
      <DialogHeader>
        <DialogTitle>Review {{ product.name }}</DialogTitle>
        <DialogDescription>One review per device, from customers whose order was delivered.</DialogDescription>
      </DialogHeader>
      <form class="space-y-4" @submit.prevent="submitReview">
        <div class="space-y-2">
          <Label>Your rating</Label>
          <RatingStars v-model:rating="reviewForm.rating" :count="null" interactive size="md" />
          <p v-if="reviewForm.errors.rating" role="alert" class="text-destructive text-sm">{{ reviewForm.errors.rating }}</p>
        </div>
        <div class="space-y-2">
          <Label for="review-title">Headline <span class="text-muted-foreground font-normal">(optional)</span></Label>
          <Input id="review-title" v-model="reviewForm.title" maxlength="80" />
        </div>
        <div class="space-y-2">
          <Label for="review-body">Your review</Label>
          <Textarea id="review-body" v-model="reviewForm.body" rows="4" required :aria-invalid="!!reviewForm.errors.body" />
          <p v-if="reviewForm.errors.body" role="alert" class="text-destructive text-sm">{{ reviewForm.errors.body }}</p>
        </div>
        <DialogFooter>
          <Button type="button" variant="ghost" @click="reviewOpen = false">Cancel</Button>
          <Button type="submit" :disabled="reviewForm.processing">
            <Star v-if="!reviewForm.processing" aria-hidden="true" />
            {{ reviewForm.processing ? 'Publishing…' : 'Publish review' }}
          </Button>
        </DialogFooter>
      </form>
    </DialogContent>
  </Dialog>
</template>
